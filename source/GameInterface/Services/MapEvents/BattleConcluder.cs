using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents;

/// <summary>Writes a battle's result state, which for a victory also gives out the prisoners and the loot.</summary>
public interface IBattleConcluder
{
    /// <summary>
    /// [Game thread] Writes the state unless the battle already has one, and reports it as
    /// <see cref="BattleStateChangeProcessed"/>. <paramref name="hostEpoch"/> is the host epoch the mission reports belong to,
    /// or null when the server decided the battle itself just now. Returns whether the battle has the state now.
    /// </summary>
    bool TryConclude(string mapEventId, BattleState battleState, int? hostEpoch);
}

/// <inheritdoc cref="IBattleConcluder"/>
internal class BattleConcluder : IBattleConcluder
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleConcluder>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IBattleHostRegistry hostRegistry;

    public BattleConcluder(IMessageBroker messageBroker, IObjectManager objectManager,
        IMapEventLogger mapEventLogger, IBattleHostRegistry hostRegistry)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.mapEventLogger = mapEventLogger;
        this.hostRegistry = hostRegistry;
    }

    // Do NOT wrap in AllowedThread. Setting BattleState to a victory state runs the native setter ->
    // OnBattleWon -> CalculateAndCommitMapEventResults -> CaptureDefeatedPartyMembers, which is the
    // server-authoritative capture path. Under AllowedThread CallOriginalPolicy.IsOriginalAllowed() is
    // true, so the coop capture interceptors (PlayerStartCaptivityPatches, TakePrisonerActionPatches and
    // the PartyBelongedToAsPrisoner sync) all run the original and the capture is never replicated -
    // the client gets no capture UI and the player party is never parked. The server's BattleState
    // setter does not re-broadcast (MapEventPatches.Prefix_BattleState returns without publishing on the
    // server), so no AllowedThread is needed to prevent an echo.
    public bool TryConclude(string mapEventId, BattleState battleState, int? hostEpoch)
    {
        bool applied = false;
        bool publishConclusion = false;
        MapEvent mapEvent = null;
        string[] playerPartyIds = Array.Empty<string>();
        try
        {
            if (!objectManager.TryGetObjectWithLogging(mapEventId, out mapEvent))
                return false;

            mapEventLogger.DebugMapEvent(mapEvent,
                "Applying network battle state change. BattleState={BattleState}",
                battleState);

            if (mapEvent.BattleState != BattleState.None)
            {
                applied = mapEvent.BattleState == battleState;
                mapEventLogger.DebugMapEvent(mapEvent,
                    "Ignoring network battle state change because battle is already concluded. CurrentBattleState={CurrentBattleState}, IncomingBattleState={IncomingBattleState}",
                    mapEvent.BattleState,
                    battleState);
                return applied;
            }

            // CampaignMissionComponent sets this on an attacker client before its result-ready report, and a walls
            // peer's pull-back report can arrive after the keep opened. The server keeps the map event unresolved
            // until the coop completion barrier finalizes the ambush or the keep ends.
            if (ModInformation.IsServer && battleState == BattleState.DefenderPullBack &&
                mapEvent.HoldsPullBackOnServer())
                return false;

            bool isVictory = battleState == BattleState.AttackerVictory || battleState == BattleState.DefenderVictory;
            // BR-102: even the correct sender may hold stale authority — a report stamped with the epoch
            // of an earlier hosting stint (in flight across a migration, or from a former host that has
            // since been re-promoted) must not conclude the battle. Only a report stamped with the
            // CURRENT assignment's epoch is honored. A conclusion the server decided itself carries none.
            if (isVictory && hostEpoch.HasValue && hostRegistry.TryGet(mapEventId, out var hostAssignment) &&
                hostEpoch != hostAssignment.Epoch)
            {
                Logger.Information("Refused battle state {BattleState} for {MapEventId}: stale host epoch {Stale} (current {Current})",
                    battleState, mapEventId, hostEpoch, hostAssignment.Epoch);
                return false;
            }

            playerPartyIds = MapEventPlayerPartyCollector.CollectPartyIds(mapEvent, objectManager);
            publishConclusion = isVictory;

            mapEvent.BattleState = battleState;
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to apply battle state {BattleState} to {MapEventId}", battleState, mapEventId);
        }
        finally
        {
            applied |= mapEvent?.BattleState == battleState;
            // Victory finalization is separate from the native result commit, so run it even if a later
            // callback in the BattleState setter threw after the state itself changed.
            if (applied && publishConclusion)
                messageBroker.Publish(this, new MapEventConcluded(mapEventId, playerPartyIds));

            messageBroker.Publish(this, new BattleStateChangeProcessed(mapEventId, battleState, applied));
        }

        return applied;
    }
}
