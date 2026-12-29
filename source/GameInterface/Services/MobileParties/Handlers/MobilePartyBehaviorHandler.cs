using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.GameMenus;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.MobilePartyAIs;
using GameInterface.Services.ObjectManager;
using static GameInterface.Services.ObjectManager.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.MobileParties.Handlers;

/// <summary>
/// Handles synchronization of the <see cref="MobilePartyAi"/>'s behavior on the campaign map, which includes
/// target positions and target entities used for updating movement.
/// </summary>
/// <remarks>
/// Important note: <see cref="MobilePartyAi"/> is also present in player-controlled parties, where it is 
/// responsible for pathfinding and movement.
/// </remarks>
/// <seealso cref="AiBehavior"/>
internal class MobilePartyBehaviorHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<MobilePartyBehaviorHandler>();

    private readonly Dictionary<string, PartyBehaviorUpdateData> latestPredictions = new Dictionary<string, PartyBehaviorUpdateData>();
    private readonly IMessageBroker messageBroker;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IMobilePartyInterface mobilePartyInterface;
    private readonly IObjectManager objectManager;
    private readonly IMobilePartyBehaviorSnapshot mobilePartyBehaviorSnapshot;
    private readonly IPartyNavigationRepair partyNavigationRepair;
    private readonly IMenuOptionsRefresher menuOptionsRefresher;
    private readonly IPartyPositionAuthority positionAuthority;
    private uint lastPointOrderSequence;

    public MobilePartyBehaviorHandler(
        IMessageBroker messageBroker,
        IControllerIdProvider controllerIdProvider,
        IMobilePartyInterface mobilePartyInterface,
        IObjectManager objectManager,
        IMobilePartyBehaviorSnapshot mobilePartyBehaviorSnapshot,
        IPartyNavigationRepair partyNavigationRepair,
        IMenuOptionsRefresher menuOptionsRefresher,
        IPartyPositionAuthority positionAuthority)
    {
        this.partyNavigationRepair = partyNavigationRepair;
        this.messageBroker = messageBroker;
        this.controllerIdProvider = controllerIdProvider;
        this.mobilePartyInterface = mobilePartyInterface;
        this.objectManager = objectManager;
        this.mobilePartyBehaviorSnapshot = mobilePartyBehaviorSnapshot;
        this.menuOptionsRefresher = menuOptionsRefresher;
        this.positionAuthority = positionAuthority;

        messageBroker.Subscribe<PartyBehaviorChangeAttempted>(Handle_PartyBehaviorChanged);
        messageBroker.Subscribe<UpdatePartyBehavior>(Handle_UpdatePartyBehavior);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PartyBehaviorChangeAttempted>(Handle_PartyBehaviorChanged);
        messageBroker.Unsubscribe<UpdatePartyBehavior>(Handle_UpdatePartyBehavior);
    }

    public void Handle_PartyBehaviorChanged(MessagePayload<PartyBehaviorChangeAttempted> obj)
    {
        var party = obj.What.Party;

        if (ModInformation.IsClient && !party.IsControlledByThisInstance())
            return;

        if (!mobilePartyBehaviorSnapshot.TryCreate(
                party,
                out PartyBehaviorUpdateData data))
            return;

        data.ForcePosition = obj.What.ForcePosition;
        // Unforced changes keep the party's own sea state from the snapshot instead of the message's default
        if (obj.What.ForcePosition)
            data.IsCurrentlyAtSea = obj.What.IsCurrentlyAtSea;
        data.ResetMovementToHold = obj.What.ResetMovementToHold;

        if (ModInformation.IsClient)
        {
            data.OriginControllerId = controllerIdProvider.ControllerId;
            if (!ModInformation.IsNavalEnabled && data.PartyMoveMode == MoveModeType.Point &&
                !data.ForcePosition && !data.ResetMovementToHold)
                data.PointOrderSequence = ++lastPointOrderSequence;

            latestPredictions[data.MobilePartyId] = data;
            messageBroker.Publish(this, new ControlledPartyBehaviorUpdated(data));
            return;
        }

        messageBroker.Publish(this, new PartyBehaviorUpdated(ref data));
    }

    public void Handle_UpdatePartyBehavior(MessagePayload<UpdatePartyBehavior> obj)
    {
        var data = obj.What.BehaviorUpdateData;

        Action apply = () =>
        {
            if (!objectManager.TryGetObjectWithLogging(data.MobilePartyId, out MobileParty party))
                return;

            // Vanilla ignores orders on a raft or ferry, so keep the server's move and resend it when the owner's order differs
            if (ModInformation.IsServer && IsOwnerOrderDuringNavalAutoTravel(party.IsInNavalAutoTravel, data.OriginControllerId))
            {
                // No requester on the resend, otherwise the owner reads it as its own echo and keeps its stale order
                if (OwnerOrderDiffers(data, party.DefaultBehavior, party.TargetPosition))
                    PublishAuthoritativeBehavior(party, originControllerId: null, forcePosition: false, resetMovementToHold: false);
                return;
            }

            bool isSelfEcho = ModInformation.IsClient &&
                party.IsControlledByThisInstance() &&
                !string.IsNullOrEmpty(data.OriginControllerId) &&
                string.Equals(data.OriginControllerId, controllerIdProvider.ControllerId, StringComparison.Ordinal);

            // Reapply the newest local command if an authoritative update arrived before its echo.
            if (!TrySelectBehaviorUpdate(isSelfEcho, latestPredictions, ref data))
                return;

            List<MobileParty> attachedParties = null;
            if (ModInformation.IsServer && data.ForcePosition)
            {
                attachedParties = party.ApplyForcedPositionWithAttachedParties(data.PartyPosition, data.IsCurrentlyAtSea);
                if (data.ResetMovementToHold)
                {
                    party.SetMoveModeHold();
                    party.ResetNavigationToHold();
                }
            }

            IInteractablePoint interactablePoint = null;
            // AllowedThread keeps outbound movement patches quiet while the complete snapshot is replayed.
            using (new AllowedThread())
            {
                if ((!ModInformation.IsServer || !data.ResetMovementToHold) &&
                    !mobilePartyBehaviorSnapshot.TryApply(
                        party,
                        data,
                        out interactablePoint))
                    return;

                if (ModInformation.IsClient && data.ForcePosition)
                    party.ApplyForcedPosition(data.PartyPosition, data.IsCurrentlyAtSea);

                // A party spawned at sea or one whose transition only ran on the server has no local transition to get there
                if (ModInformation.IsClient && !data.ForcePosition && !party.IsControlledByThisInstance() &&
                    !party.IsTransitionInProgress && party.IsCurrentlyAtSea != data.IsCurrentlyAtSea)
                    party.IsCurrentlyAtSea = data.IsCurrentlyAtSea;

                if (ModInformation.IsClient && data.ResetMovementToHold)
                {
                    party.SetMoveModeHold();
                    party.ResetNavigationToHold();
                }

                if (MobilePartyAiConfig.DEBUG)
                {
                    Logger.Debug(
                        "Setting AI behavior. PartyId: {PartyId}, Behavior: {Behavior}, TargetParty: {TargetParty}, BestTargetPoint: {BestTargetPoint}",
                        data.MobilePartyId,
                        data.NewAiBehavior,
                        interactablePoint,
                        data.BestTargetPoint);
                }

                if (ModInformation.IsClient)
                {
                    // Two clicks on the same destination can have different starts.
                    if (isSelfEcho && data.PointOrderSequence != 0 &&
                        data.PointOrderSequence == obj.What.BehaviorUpdateData.PointOrderSequence)
                        ReconcilePredictedPath(party, obj.What.BehaviorUpdateData);

                    // Moving parties already simulate the replicated target, so an in-flight snapshot is stale.
                    if (!data.ForcePosition && !isSelfEcho && positionAuthority.TakesServerPosition(
                            party.PartyMoveMode == MoveModeType.Hold,
                            party.Position,
                            data.PartyPosition))
                        party.Position = data.PartyPosition;
                }

                // Menu options read the sea state and the anchor, so refresh after every forced position, not only a sea state flip
                if (ModInformation.IsClient && data.ForcePosition && party == MobileParty.MainParty)
                    menuOptionsRefresher.RefreshMenuOptions(Campaign.Current.CurrentMenuContext);
            }

            if (ModInformation.IsServer)
            {
                // Vanilla checks the target on the next movement tick, missing a detour ordered and cancelled between ticks.
                if (data.PointOrderSequence != 0 && party._pathMode && party._pathLastPosition != party.MoveTargetPoint)
                    party.ResetPath();

                // On a repeat the cached route already started elsewhere.
                PublishAuthoritativeBehavior(party, data.OriginControllerId, data.ForcePosition, data.ResetMovementToHold,
                    party._pathMode ? 0u : data.PointOrderSequence);

                // A player order is the moment a frozen server copy shows: free it before it is ticked.
                partyNavigationRepair.TryRepairForOrder(party);
            }

            if (attachedParties != null)
            {
                foreach (var attachedParty in attachedParties)
                    PublishAuthoritativeBehavior(attachedParty, originControllerId: null, forcePosition: true, resetMovementToHold: false);
            }
        };

        if (obj.What.AlreadyOnGameThread)
            apply();
        else
            GameThread.RunSafe(apply, context: nameof(MobilePartyBehaviorHandler));
    }

    private static void ReconcilePredictedPath(MobileParty party, PartyBehaviorUpdateData echo)
    {
        // The party may have passed its first turn by the time the reply arrives.
        var target = party.MoveTargetPoint;
        if (ModInformation.IsNavalEnabled || echo.ForcePosition || echo.ResetMovementToHold ||
            echo.PartyMoveMode != MoveModeType.Point || party.PartyMoveMode != MoveModeType.Point ||
            echo.MoveTargetPoint != target || echo.DesiredAiNavigationType != party.DesiredAiNavigationType ||
            !party._pathMode || party.PathBegin != 0 || party._pathLastPosition != target || party.IsFleeing())
            return;

        // Only join a route that starts within one agent radius on the same land face.
        const float LandAgentRadius = 0.3f;
        var start = echo.PartyPosition;
        var current = party.Position;
        if (!start.IsOnLand || !current.IsOnLand || !target.IsOnLand || start.Distance(current) > LandAgentRadius ||
            !start.Face.IsValid() || start.Face.FaceIndex != current.Face.FaceIndex)
            return;

        // Match MobileParty.ComputePath, including the order of the two region costs.
        var scene = Campaign.Current.MapSceneWrapper;
        var model = Campaign.Current.Models.PartyNavigationModel;
        int[] excluded = model.GetInvalidTerrainTypesForNavigationType(party._lastComputedPathNavigationType);
        var path = new NavigationPath();
        if (!scene.GetPathBetweenAIFaces(start.Face, party.PathLastFace, start.ToVec2(), target.ToVec2(),
                LandAgentRadius, path, excluded, 2f, party.GetRegionSwitchCostFromSeaToLand(), party.GetRegionSwitchCostFromLandToSea()) ||
            path.Size == 0)
            return;

        // Steer straight to the first corner only if it is still ahead and reachable from here.
        var first = path[0];
        var here = current.ToVec2();
        var fromHere = first - here;
        if (fromHere.DotProduct(first - start.ToVec2()) <= 0f || fromHere.DotProduct(party.Path[0] - here) <= 0f ||
            !scene.IsLineToPointClear(current.Face, here, first, LandAgentRadius))
            return;

        // The radius check has no terrain exclusions. Use the same mesh tolerance as Army.GetRelativePositionForParty.
        var reachable = scene.GetLastPointOnNavigationMeshFromPositionToDestination(current.Face, here, first, excluded);
        if ((reachable - first).LengthSquared > 2.25E-06f)
            return;

        party.Path = path;
        party.NextTargetPosition = new CampaignVec2(first, isOnLand: true);
        party.NextLongTermPathPoint = party.NextTargetPosition;
    }

    private void PublishAuthoritativeBehavior(MobileParty party, string originControllerId, bool forcePosition,
        bool resetMovementToHold, uint pointOrderSequence = 0)
    {
        if (!mobilePartyBehaviorSnapshot.TryCreate(
                party,
                out PartyBehaviorUpdateData authoritativeData))
        {
            Logger.Warning("Failed to snapshot the authoritative behavior of {PartyId}, clients get no update", party.StringId);
            return;
        }

        authoritativeData.OriginControllerId = originControllerId;
        authoritativeData.PointOrderSequence = pointOrderSequence;
        authoritativeData.ForcePosition = forcePosition;
        authoritativeData.ResetMovementToHold = resetMovementToHold;
        messageBroker.Publish(this, new PartyBehaviorUpdated(ref authoritativeData));
    }

    // Server-authored updates such as debug teleports leave the origin null and apply as usual
    internal static bool IsOwnerOrderDuringNavalAutoTravel(bool isInNavalAutoTravel, string originControllerId) =>
        isInNavalAutoTravel && !string.IsNullOrEmpty(originControllerId);

    // Whether the owner asked for a different behavior or target than the server's raft or ferry move
    internal static bool OwnerOrderDiffers(PartyBehaviorUpdateData data, AiBehavior defaultBehavior, CampaignVec2 targetPosition) =>
        data.DefaultBehavior != defaultBehavior || data.TargetPosition != targetPosition;

    internal static bool TrySelectBehaviorUpdate(
        bool isSelfEcho,
        IReadOnlyDictionary<string, PartyBehaviorUpdateData> latestPredictions,
        ref PartyBehaviorUpdateData data)
    {
        if (!isSelfEcho)
            return true;

        var partyId = Compact(data.MobilePartyId, typeof(MobileParty));
        return latestPredictions.TryGetValue(partyId, out data);
    }
}
