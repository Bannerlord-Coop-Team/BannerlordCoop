using Common;
using Common.Logging;
using Common.Messaging;
using Coop.Api.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.Players;
using Helpers;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace GameInterface.Services.MobileParties.Extensions;

public static class MobilePartyExtensions
{
    private static readonly ILogger Logger = LogManager.GetLogger<MobileParty>();

    internal const float LandAgentRadius = 0.3f;

    /// <summary>Computes a fresh route and its query parameters without changing the party's cached path.</summary>
    internal static (bool Found, NavigationPath Path, float Radius, int[] Excluded, int SeaToLand, int LandToSea)
        QueryPath(this MobileParty party, CampaignVec2 start, CampaignVec2 target, MobileParty.NavigationType navigation)
    {
        // Mirror MobileParty.ComputePath without overwriting the party's route. Recheck the radius, multiplier
        // and cost order on game updates. Vanilla passes sea to land first despite the scene parameter names.
        const float ExtraCostMultiplier = 2f;
        var model = Campaign.Current.Models.PartyNavigationModel;
        var scene = Campaign.Current.MapSceneWrapper;
        float radius = party.IsCurrentlyAtSea ? model.GetEmbarkDisembarkThresholdDistance() : LandAgentRadius;
        int[] excluded = model.GetInvalidTerrainTypesForNavigationType(navigation);
        int seaToLand = party.GetRegionSwitchCostFromSeaToLand();
        int landToSea = party.GetRegionSwitchCostFromLandToSea();
        var path = new NavigationPath();
        bool found = scene.GetPathBetweenAIFaces(start.Face, target.Face, start.ToVec2(), target.ToVec2(),
            radius, path, excluded, ExtraCostMultiplier, seaToLand, landToSea);
        return (found, path, radius, excluded, seaToLand, landToSea);
    }

    /// <summary>
    /// Check to see if the Party is controlled by this client or server.
    /// </summary>
    /// <param name="party">MobileParty to check that is controlled</param>
    /// <returns>true if is controlled otherwise false.</returns>
    public static bool IsControlledByThisInstance(this MobileParty party)
    {
        if (party is null)
        {
            Logger.Error("{parameterName} was null", nameof(party));
            return false;
        }

        if (ModInformation.IsServer)
        {
            // Server controls all non-player objects
            return !PlayerManager.TryGetControlledObjectInfo(party, out var _);
        }

        if (!PlayerManager.TryGetControlledObjectInfo(party, out var controlledObjectInfo))
            return false;

        return controlledObjectInfo.IsControlled;
    }

    /// <summary>
    /// Checks to see if the MobileParty is controlled by a player.
    /// </summary>
    /// <param name="party">The mobile party that may be controlled by a player</param>
    /// <returns>return true if the MobileParty is a player otherwise false.</returns>
    public static bool IsPlayerParty(this MobileParty party)
    {
        if (party is null)
        {
            Logger.Error("{parameterName} was null", nameof(party));
            return false;
        }

        return PlayerManager.TryGetControlledObjectInfo(party, out var _);
    }

    // A settlement capture removes the leader from the roster but leaves the party active.
    internal static bool IsAvailableForConversation(this MobileParty party) =>
        party.IsActive && party.LeaderHero is { IsPrisoner: false };

    /// <summary>Whether a player's party at sea stays on water for this target.</summary>
    internal static bool StaysOnWater(this MobileParty party, CampaignVec2 target) =>
        party.IsCurrentlyAtSea &&
        (party.IsMainParty || party.IsPlayerParty()) &&
        NavigationHelper.IsPositionValidForNavigationType(target, MobileParty.NavigationType.Naval);

#if DEBUG
    /// <summary>Whether an active player or AI party of <paramref name="kingdom"/> has a hero leader and no army, attachments, map event, settlement or besieger camp.</summary>
    internal static bool IsIdleAlliedLord(this MobileParty party, Kingdom kingdom) =>
        party.IsActive && party.MapFaction == kingdom && party.LeaderHero != null &&
        party.Army == null && party.AttachedTo == null && party.AttachedParties.Count == 0 &&
        party.MapEvent == null && party.CurrentSettlement == null && party.BesiegerCamp == null;
#endif

    /// <summary>Whether <paramref name="party"/> is inside a settlement whose besieger camp is led by <paramref name="besieger"/>.</summary>
    internal static bool IsBesiegedByCampLeader(this MobileParty party, MobileParty besieger)
    {
        return party.CurrentSettlement?.SiegeEvent?.BesiegerCamp?.LeaderParty == besieger;
    }

    public static void SetCurrentSettlementDirectly(this MobileParty party, Settlement settlement)
    {
        party._currentSettlement = settlement;
    }

    /// <summary>Hold locally and on the server because the leave reply skips the usual hold in Finish.</summary>
    internal static void HoldAndPublish(this MobileParty party, IMessageBroker messageBroker)
    {
        party.SetMoveModeHold();
        // Quest replay also runs under AllowedThread, which skips the movement patch's navigation reset.
        party.SetNavigationModeHold();
        messageBroker.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }

    /// <summary>
    /// Stops a party at its current position and asks its AI to re-pick a behavior, by clearing the
    /// navigation fields directly. The engine's own <c>MobileParty.SetNavigationModeHold</c> does exactly
    /// this, but it's <c>internal</c> so the mod can't call it; and the public <c>SetMoveModeHold</c> is not
    /// a substitute - it resets the AI behavior but leaves <c>PartyMoveMode</c>/<c>MoveTargetParty</c> set,
    /// which is the stale Party-mode targeting that <c>GetTargetCampaignPosition</c> dereferences (a null
    /// <c>MoveTargetParty</c>) after a save/reload.
    /// </summary>
    public static void ResetNavigationToHold(this MobileParty party)
    {
        party.PartyMoveMode = MoveModeType.Hold;
        party.MoveTargetParty = null;
        // Match MoveTargetPoint to Position so IsMoving (Position != MoveTargetPoint) goes false and the
        // party leaves the moving tick list instead of being ticked every frame as a held "moving" party.
        party.MoveTargetPoint = party.Position;
        party.NextTargetPosition = party.Position;
        // Ai can be null for a not-yet-fully-synced party (the tick patches guard for it), and this runs
        // outside their try/catch, so only request the re-think when Ai exists. The navigation resets
        // above are what actually clear the stale targeting and they don't need Ai.
        if (party.Ai != null)
        {
            party.Ai.RethinkAtNextHourlyTick = true;
        }

        if (ModInformation.IsServer &&
            !CallOriginalPolicy.IsOriginalAllowed() &&
            party.IsActive)
            GameThread.RunSafe(() => MessageBroker.Instance.Publish(party, new PartyBehaviorChangeAttempted(party)));
    }

    /// <summary>
    /// Clears the computed path so the next tick computes a new one from the current position.
    /// </summary>
    public static void ResetPath(this MobileParty party)
    {
        party._pathMode = false;
        party._aiPathNotFound = false;
        party.PathLastFace = PathFaceRecord.NullFaceRecord;
        party.PathBegin = 0;
        party.NextTargetPosition = party.Position;
        party._lastComputedPathNavigationType = MobileParty.NavigationType.None;
    }

    /// <summary>Applies a server forced position and sea state, cancelling a local transition that would undo them.</summary>
    public static void ApplyForcedPosition(this MobileParty party, CampaignVec2 position, bool isCurrentlyAtSea)
    {
        // A local transition that finishes after this would flip IsCurrentlyAtSea away from the forced state
        if (party.IsTransitionInProgress)
            party.CancelNavigationTransition();

        party.Position = position;

        if (party.IsCurrentlyAtSea != isCurrentlyAtSea)
            party.ChangeIsCurrentlyAtSeaCheat();
    }

    /// <summary>
    /// Applies a server forced position and moves the army's attached parties along with it.
    /// </summary>
    /// <returns>The attached parties that were moved, or null when the party has no army.</returns>
    public static List<MobileParty> ApplyForcedPositionWithAttachedParties(
        this MobileParty party,
        CampaignVec2 position,
        bool isCurrentlyAtSea)
    {
        party.ApplyForcedPosition(position, isCurrentlyAtSea);

        if (party.Army == null)
            return null;

        List<MobileParty> attachedParties = null;
        foreach (var attachedParty in party.Army.LeaderParty.AttachedParties)
        {
            if (attachedParty == party)
                continue;

            attachedParty.Position = position;
            attachedParties ??= new List<MobileParty>();
            attachedParties.Add(attachedParty);
        }

        return attachedParties;
    }
}
