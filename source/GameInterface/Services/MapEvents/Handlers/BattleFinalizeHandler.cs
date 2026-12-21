using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Barters;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Settlements.Interfaces;
using GameInterface.Services.SiegeEvents.Patches;
using GameInterface.Services.Villages.Messages;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>[Server] Finalizes a map event right away and says whether it worked.</summary>
public interface IServerMapEventFinalizer
{
    /// <summary>
    /// Finalizes <paramref name="mapEvent"/> on the game thread and closes every involved player's encounter, as a
    /// server-local finalize request does. Returns whether the map event is finalized afterwards.
    /// </summary>
    bool TryFinalize(MapEvent mapEvent);
}

/// <summary>
/// Owns finalizing a map event and tearing its encounter down (split out of <see cref="BattleHandler"/>). The
/// server finalizes on an explicit leave (<see cref="NetworkMapEventFinalizeAttempted"/>) and automatically on a
/// concluded victory (<see cref="MapEventConcluded"/>), deduping so <c>FinalizeEventAux</c> never runs twice, and
/// tells every involved player to close its encounter (<see cref="NetworkClosePvpEncounter"/>). The requester-only
/// <see cref="NetworkMapEventFinalized"/> reply remains as the no-player-party fallback.
/// </summary>
internal class BattleFinalizeHandler : IHandler, IServerMapEventFinalizer
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleFinalizeHandler>();

    // Server-side: map events whose finalize has already run, so a duplicate finalize is ignored. A battle can
    // be finalized twice: the host leaves (finalize #1), host migration promotes another player, and that new
    // host's own "done" sends finalize #2. Re-running MapEvent.FinalizeEventAux re-forfeits the rosters (the same
    // troop removed twice -> the client roster goes negative). Keyed by the event INSTANCE via a weak table, so
    // it self-evicts when the event is GC'd (no growth, no eviction race vs. a duplicate that arrives a second
    // later) and never conflates two distinct events that happen to share an object id.
    private static readonly object FinalizedMarker = new object();
    private readonly ConditionalWeakTable<MapEvent, object> finalizedMapEvents = new ConditionalWeakTable<MapEvent, object>();
    private readonly object finalizedMapEventsLock = new object();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IMobilePartyBehaviorSnapshot mobilePartyBehaviorSnapshot;
    private readonly INetwork network;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IBattleTroopReserveBuilder reserveBuilder;
    private readonly ISettlementInterface settlementInterface;
    private readonly IBattleHostRegistry hostRegistry;
    private readonly IPlayerManager playerManager;
    private readonly ISiegeMapEventLeaderReconciler siegeMapEventLeaderReconciler;
    private readonly IBattleHostRetentionPolicy retentionPolicy;
    private readonly IStalledMapEventResolver stalledMapEventResolver;

    public BattleFinalizeHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IMobilePartyBehaviorSnapshot mobilePartyBehaviorSnapshot,
        INetwork network,
        IMapEventLogger mapEventLogger,
        IBattleTroopReserveBuilder reserveBuilder,
        ISettlementInterface settlementInterface,
        IBattleHostRegistry hostRegistry,
        IPlayerManager playerManager,
        ISiegeMapEventLeaderReconciler siegeMapEventLeaderReconciler,
        IBattleHostRetentionPolicy retentionPolicy,
        IStalledMapEventResolver stalledMapEventResolver)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.mobilePartyBehaviorSnapshot = mobilePartyBehaviorSnapshot;
        this.network = network;
        this.mapEventLogger = mapEventLogger;
        this.reserveBuilder = reserveBuilder;
        this.settlementInterface = settlementInterface;
        this.hostRegistry = hostRegistry;
        this.playerManager = playerManager;
        this.siegeMapEventLeaderReconciler = siegeMapEventLeaderReconciler;
        this.retentionPolicy = retentionPolicy;
        this.stalledMapEventResolver = stalledMapEventResolver;

        messageBroker.Subscribe<MapEventFinalizeAttempted>(Handle_MapEventFinalizeAttempted);
        messageBroker.Subscribe<NetworkMapEventFinalizeAttempted>(Handle_NetworkMapEventFinalizeAttempted);
        messageBroker.Subscribe<NetworkMapEventFinalized>(Handle_NetworkMapEventFinalized);
        messageBroker.Subscribe<MapEventConcluded>(Handle_MapEventConcluded);
        messageBroker.Subscribe<AuthoritativeSiegeAmbushCompletionRequested>(Handle_AuthoritativeSiegeAmbushCompletionRequested);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MapEventFinalizeAttempted>(Handle_MapEventFinalizeAttempted);
        messageBroker.Unsubscribe<NetworkMapEventFinalizeAttempted>(Handle_NetworkMapEventFinalizeAttempted);
        messageBroker.Unsubscribe<NetworkMapEventFinalized>(Handle_NetworkMapEventFinalized);
        messageBroker.Unsubscribe<MapEventConcluded>(Handle_MapEventConcluded);
        messageBroker.Unsubscribe<AuthoritativeSiegeAmbushCompletionRequested>(Handle_AuthoritativeSiegeAmbushCompletionRequested);
    }

    private void Handle_MapEventFinalizeAttempted(MessagePayload<MapEventFinalizeAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out string mapEventId))
            return;

        if (MapEventConfig.Debug)
            mapEventLogger.DebugMapEvent(payload.What.MapEvent, "Map event finalize attempted. Sending network message to finalize map event on all clients.");

        var message = new NetworkMapEventFinalizeAttempted(mapEventId);
        if (ModInformation.IsServer)
        {
            Handle_NetworkMapEventFinalizeAttempted(new MessagePayload<NetworkMapEventFinalizeAttempted>(payload.Who, message));
            return;
        }

        network.SendAll(message);
    }

    private void Handle_NetworkMapEventFinalizeAttempted(MessagePayload<NetworkMapEventFinalizeAttempted> payload)
    {
        // Stamped on arrival, so a refusal queued past a replacement mission's start is not that mission's Leave.
        var arrivedAt = Stopwatch.GetTimestamp();
        // A leaving side leader closes its menu right after sending this and never asks again, so the whole
        // finalize runs on the game thread and an expired one is queued again.
        GameThread.RunCleanupSafe(() => FinalizeAttemptedOnGameThread(payload, arrivedAt),
            context: nameof(Handle_NetworkMapEventFinalizeAttempted));
    }

    private void FinalizeAttemptedOnGameThread(
        MessagePayload<NetworkMapEventFinalizeAttempted> payload,
        long arrivedAt)
    {
        var requester = payload.Who as NetPeer;

        if (TryLeaveSharedHideout(requester, payload.What.MapEventId))
            return;

        // Finalize requests and mission membership use different network paths. A host can therefore send vanilla's
        // finalize while its MissionLeft is still in flight. Keep that request with the battle instead of destroying
        // the map event under the remaining mission members; the completion handler applies it once the instance is
        // empty if no result arrives.
        if (requester != null &&
            objectManager.TryGetObject<MapEvent>(payload.What.MapEventId, out var occupiedMapEvent) &&
            stalledMapEventResolver.HasOccupiedBattleMission(occupiedMapEvent))
        {
            if (playerManager.TryGetPlayer(requester, out var activePlayer))
            {
                Logger.Information("Refused finalize of {MapEventId} from {ControllerId}: mission is still occupied",
                    payload.What.MapEventId, activePlayer.ControllerId);
                KeepSideLeaderRefusal(activePlayer, payload.What.MapEventId, arrivedAt);
            }

            return;
        }

        // Only the elected battle host may finalize a live shared battle: a client whose local mission
        // concluded early still runs vanilla's FinalizeEvent back on the map, and applying that here
        // would tear the battle down under everyone else (forced encounter close mid-mission). No reply
        // on a refusal — the finalized reply would pull the refused client off the menu vanilla parked
        // it on. Server-local publishes (requester null) and battles with no elected host pass.
        if (requester != null && hostRegistry.TryGet(payload.What.MapEventId, out var hostAssignment))
        {
            var isHost = playerManager.TryGetPlayer(requester, out var requestingPlayer)
                && requestingPlayer.ControllerId == hostAssignment.HostControllerId;
            if (!isHost)
            {
                Logger.Information("Refused finalize of {MapEventId} from non-host peer {PeerId}",
                    payload.What.MapEventId, requester.Id);
                KeepSideLeaderRefusal(requestingPlayer, payload.What.MapEventId, arrivedAt);
                return;
            }

            if (retentionPolicy.DefersHostFinalize(payload.What.MapEventId))
            {
                Logger.Information("Refused finalize of {MapEventId} from host {ControllerId}: its naval result waits for the server's conclusion",
                    payload.What.MapEventId, requestingPlayer.ControllerId);
                return;
            }
        }

        if (!objectManager.TryGetObjectWithLogging(payload.What.MapEventId, out MapEvent mapEvent))
        {
            if (requester != null)
                network.Send(requester, new NetworkMapEventFinalized(payload.What.MapEventId));

            return;
        }

        if (FinalizeAndCloseEncounters(mapEvent, payload.What.MapEventId))
            return;

        if (requester != null)
            network.Send(requester, new NetworkMapEventFinalized(payload.What.MapEventId));
    }

    /// <inheritdoc/>
    public bool TryFinalize(MapEvent mapEvent)
    {
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetIdWithLogging(mapEvent, out string mapEventId))
                FinalizeAndCloseEncounters(mapEvent, mapEventId);
        }, blocking: true, context: nameof(TryFinalize));
        return mapEvent.IsFinalized;
    }

    // Returns whether any involved player party was told to close its encounter.
    private bool FinalizeAndCloseEncounters(MapEvent mapEvent, string mapEventId)
    {
        if (MapEventConfig.Debug)
            mapEventLogger.DebugMapEvent(mapEvent, "Finalizing map event.");

        var playerPartyIds = FinalizeAndCollectPlayers(mapEvent);

        // Tell every involved player party to close its encounter menu through the same path. The legacy
        // requester-only finalized reply tears down a different local path and can leave a stale encounter menu
        // in live p2p hostile battles when player-party collection races teardown.
        if (playerPartyIds.Length == 0)
            return false;

        PvpEncounterCloseSender.Send(network, playerPartyIds, mapEventId: mapEventId);
        return true;
    }

    private bool TryLeaveSharedHideout(NetPeer requester, string mapEventId)
    {
        if (requester == null)
            return false;

        var handled = false;
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) ||
                mapEvent.EventType != MapEvent.BattleTypes.Hideout || mapEvent.BattleState != BattleState.None)
                return;

            if (!playerManager.TryGetPlayer(requester, out var player) ||
                !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party) ||
                party.MapEvent != mapEvent)
            {
                handled = true;
                return;
            }

            handled = true;
            LeaveOrFinalizeSharedHideout(requester, mapEvent, party);
        }, blocking: true, context: nameof(TryLeaveSharedHideout));
        return handled;
    }

    private void LeaveOrFinalizeSharedHideout(NetPeer requester, MapEvent mapEvent, MobileParty party)
    {
        if (HasConnectedPlayerOnSameSide(party))
        {
            messageBroker.Publish(requester, new PlayerLeaveBattleAttempted(party.Party));
            return;
        }

        messageBroker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
    }

    // Keeps a side leader's refused finalize (BR-017). Coop's Leave sends a finalize only for a side leader (joiners
    // use PlayerLeaveBattleAttempted); vanilla's FinalizeEvent can also send one from a non-leader, which is not kept.
    private void KeepSideLeaderRefusal(Player player, string mapEventId, long arrivedAt)
    {
        if (player == null)
            return;

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party))
            return;

        if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent))
        {
            Logger.Debug("Not keeping the refused finalize of {MapEventId}: the map event is gone", mapEventId);
            return;
        }

        if (party.MapEvent == mapEvent && party.Party.LeadsItsMapEventSide())
            messageBroker.Publish(this, new SideLeaderFinalizeRefused(mapEventId, arrivedAt));
    }

    private bool HasConnectedPlayerOnSameSide(MobileParty party)
    {
        foreach (var participant in playerManager.Players)
        {
            if (playerManager.IsConnected(participant) &&
                objectManager.TryGetObject<MobileParty>(participant.MobilePartyId, out var otherParty) &&
                otherParty != party && otherParty.Party.MapEventSide == party.Party.MapEventSide)
                return true;
        }

        return false;
    }

    /// <summary>
    /// [Server] A battle reached a victory state — finalize it and close EVERY involved player's encounter, so a
    /// concluded coop battle tears down without the player leaving the post-battle menu (the auto-finalize on
    /// conclusion). There is no single leaver here, so the close instruction covers all involved players directly.
    /// </summary>
    private void Handle_MapEventConcluded(MessagePayload<MapEventConcluded> payload)
    {
        if (ModInformation.IsClient) return;

        var knownPlayerPartyIds = MapEventPlayerPartyCollector.Combine(payload.What.PlayerPartyIds);
        var closeAlreadySent = !string.IsNullOrEmpty(payload.What.SurrenderedPartyId);
        if (!objectManager.TryGetObjectWithLogging(payload.What.MapEventId, out MapEvent mapEvent))
        {
            if (!closeAlreadySent && knownPlayerPartyIds.Length > 0)
                PvpEncounterCloseSender.Send(network, knownPlayerPartyIds, payload.What.SurrenderedPartyId, payload.What.MapEventId);

            return;
        }

        if (MapEventConfig.Debug)
            mapEventLogger.DebugMapEvent(mapEvent, "Battle concluded; auto-finalizing and closing every involved player's encounter.");

        // Fires automatically on every victory, so guard the game thread: a finalize edge case must not escape
        // and tear down the campaign tick.
        try
        {
            var playerPartyIds = FinalizeAndCollectPlayers(mapEvent, knownPlayerPartyIds);

            if (!closeAlreadySent && playerPartyIds.Length > 0)
                PvpEncounterCloseSender.Send(network, playerPartyIds, payload.What.SurrenderedPartyId, payload.What.MapEventId);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to auto-finalize concluded map event");
        }
    }

    private void Handle_AuthoritativeSiegeAmbushCompletionRequested(
        MessagePayload<AuthoritativeSiegeAmbushCompletionRequested> payload)
    {
        if (ModInformation.IsClient) return;

        var completion = payload.What;
        bool applied = false;
        try
        {
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(completion.MapEventId, out var mapEvent))
                return;

            if (mapEvent.IsFinalized)
            {
                applied = true;
                return;
            }

            if (!mapEvent.IsSiegeAmbush || mapEvent.BattleState != BattleState.None)
                return;

            var playerPartyIds = FinalizeAndCollectPlayers(mapEvent);
            applied = mapEvent.IsFinalized;
            if (applied && playerPartyIds.Length > 0)
                PvpEncounterCloseSender.Send(network, playerPartyIds, mapEventId: completion.MapEventId);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to finalize completed siege ambush {MapEventId}", completion.MapEventId);
        }
        finally
        {
            messageBroker.Publish(this, new BattleStateChangeProcessed(
                completion.MapEventId,
                BattleState.DefenderPullBack,
                applied));
        }
    }

    /// <summary>
    /// [Server] Finalize <paramref name="mapEvent"/> on the game thread, capturing the involved player party ids
    /// first (finalize clears them) so they get a reliable server-addressed encounter close instead of each
    /// racing its own local teardown. <see cref="GameThread.Run"/> runs inline when already on the game thread.
    /// </summary>
    private string[] FinalizeAndCollectPlayers(MapEvent mapEvent, string[] knownPlayerPartyIds = null)
    {
        string[] playerPartyIds = null;
        GameThread.RunSafe(() =>
        {
            // Marked in the action, otherwise an expired call would keep the mark and refuse every later finalize.
            if (!TryMarkFinalized(mapEvent))
            {
                playerPartyIds = MapEventPlayerPartyCollector.Combine(knownPlayerPartyIds);
                return;
            }

            try
            {
                FinalizeOnGameThread(mapEvent, knownPlayerPartyIds, out playerPartyIds);
            }
            finally
            {
                if (!mapEvent.IsFinalized)
                    UnmarkFinalized(mapEvent);
            }
        }, blocking: true, context: nameof(FinalizeAndCollectPlayers));
        return playerPartyIds ?? Array.Empty<string>();
    }

    private void FinalizeOnGameThread(MapEvent mapEvent, string[] knownPlayerPartyIds, out string[] finalizedPlayerPartyIds)
    {
        if (siegeMapEventLeaderReconciler.RestoreBeforeFinalize(
                mapEvent,
                out var replacedLeader,
                out var restoredLeader))
        {
            Logger.Warning(
                "Restored siege map event leader before finalization. Replaced={ReplacedLeader}, Restored={RestoredLeader}",
                replacedLeader?.MobileParty?.StringId ?? replacedLeader?.Settlement?.StringId,
                restoredLeader?.MobileParty?.StringId ?? restoredLeader?.Settlement?.StringId);
        }

        var playerPartyIds = MapEventPlayerPartyCollector.Combine(
            knownPlayerPartyIds,
            MapEventPlayerPartyCollector.CollectPartyIds(mapEvent, objectManager));

        var capturingLeader = SiegeAftermathPatches.GetPlayerCaptureLeader(mapEvent);
        var excludedIds = CollectExcludedPlayerPartyIds(mapEvent, capturingLeader);
        if (excludedIds.Count > 0)
            playerPartyIds = playerPartyIds.Where(id => !excludedIds.Contains(id)).ToArray();
        var raidAftermath = CaptureRaidAftermath(mapEvent);

        // A winning inside defender is kept off the close above, but nothing seats it on the siege-defeated
        // menu: the server tears the SiegeEvent/MapEvent down via replication, bypassing vanilla's local
        // siege-end routing, so the winner falls through to the settlement arrival menu. Capture its parties
        // + settlement now (finalize clears them) and prompt after finalize (below), behind the event destroy.
        string defenderVictorySettlementId = null;
        string[] defenderVictoryPartyIds = null;
        if (mapEvent.IsSiegeAssault && mapEvent.BattleState == BattleState.DefenderVictory)
        {
            defenderVictoryPartyIds = CollectWinningInsideDefenderPartyIds(mapEvent);
            if (defenderVictoryPartyIds.Length > 0)
                objectManager.TryGetId(mapEvent.MapEventSettlement, out defenderVictorySettlementId);
        }

        // The battle is over — drop its server-side troop reserves (ledger entry + flatten cache) so they
        // don't leak per battle. Done before FinalizeEventAux clears the parties, so the flatten-cache
        // cleanup can still enumerate them. No-op on a client (its ledger is never populated).
        reserveBuilder.ForgetMapEvent(mapEvent);

        // A siege assault that ends without a victor (attackers retreated or abandoned the fight)
        // keeps the siege in vanilla; a bare finalize would lift it. Victories finalize normally:
        // attacker victory captures the settlement, defender victory breaks the siege.
        if (mapEvent.IsSiegeAssault
            && mapEvent.BattleState != BattleState.AttackerVictory
            && mapEvent.BattleState != BattleState.DefenderVictory)
        {
            // This flag lives on the siege assault component.
            if (mapEvent.Component is SiegeAssaultEventComponent siegeAssault)
                siegeAssault._keepSiegeEvent = true;
            mapEvent.AttackerSide?.LeaderParty?.MobileParty?.RecalculateShortTermBehavior();
        }

        using (CreateHideoutFinalizeContext(mapEvent))
            mapEvent.FinalizeEventAux();

        // Keep the close ids available to the caller if a post-finalize action throws.
        finalizedPlayerPartyIds = playerPartyIds;

        ApplyRaidAftermath(raidAftermath);

        // After the destroy (same game thread, so behind it on the reliable-ordered channel).
        if (!string.IsNullOrEmpty(defenderVictorySettlementId))
            network.SendAll(new NetworkPromptSiegeDefenderVictory(defenderVictorySettlementId, defenderVictoryPartyIds));
    }

    private RaidAftermath CaptureRaidAftermath(MapEvent mapEvent)
    {
        var settlement = GetRaidFinalizationSettlement(mapEvent);
        var attackers = GetRaidAttackerPlayerParties(mapEvent);
        var leaderParty = mapEvent.AttackerSide?.LeaderParty?.MobileParty;
        NetPeer leaderPeer = null;
        bool continuesRaid = ShouldContinueRaidAfterVictory(mapEvent, settlement)
            && TryGetRaidLeaderPeer(leaderParty, out leaderPeer);
        return new RaidAftermath(settlement, attackers, leaderParty, leaderPeer, continuesRaid);
    }

    private void ApplyRaidAftermath(RaidAftermath aftermath)
    {
        if (aftermath.ContinuesRaid && objectManager.TryGetIdWithLogging(aftermath.Settlement, out var settlementId))
        {
            // Joiners go to the gate; the leader stays put because it re-requests the raid.
            var joiningAttackers = aftermath.Attackers.Where(attacker => attacker != aftermath.LeaderParty).ToArray();
            MoveRaidAttackersToSettlementGate(joiningAttackers, aftermath.Settlement);
            network.Send(aftermath.LeaderPeer, new NetworkPromptRaidContinuation(settlementId));
            return;
        }

        MoveRaidAttackersToSettlementGate(aftermath.Attackers, aftermath.Settlement);
    }

    private sealed class RaidAftermath
    {
        public RaidAftermath(Settlement settlement, MobileParty[] attackers, MobileParty leaderParty, NetPeer leaderPeer, bool continuesRaid)
        {
            Settlement = settlement;
            Attackers = attackers;
            LeaderParty = leaderParty;
            LeaderPeer = leaderPeer;
            ContinuesRaid = continuesRaid;
        }

        public Settlement Settlement { get; }
        public MobileParty[] Attackers { get; }
        public MobileParty LeaderParty { get; }
        public NetPeer LeaderPeer { get; }
        public bool ContinuesRaid { get; }
    }

    private bool TryGetRaidLeaderPeer(MobileParty leaderParty, out NetPeer leaderPeer)
    {
        leaderPeer = null;
        return leaderParty != null
            && playerManager.TryGetPlayer(leaderParty, out var leader)
            && playerManager.TryGetPeer(leader.ControllerId, out leaderPeer);
    }

    private static bool ShouldContinueRaidAfterVictory(MapEvent mapEvent, Settlement raidSettlement)
    {
        if (!mapEvent.IsRaidHostileAction())
            return false;

        if (!IsAttackerVictory(mapEvent))
            return false;

        if (raidSettlement?.Village == null)
            return false;

        if (raidSettlement.SettlementHitPoints <= 0f || raidSettlement.Village.VillageState == Village.VillageStates.Looted)
            return false;

        return true;
    }

    private bool TryMarkFinalized(MapEvent mapEvent)
    {
        lock (finalizedMapEventsLock)
        {
            if (finalizedMapEvents.TryGetValue(mapEvent, out _))
            {
                objectManager.TryGetId(mapEvent, out var duplicateId);
                Logger.Warning("Ignoring duplicate finalize for already-finalized map event {MapEventId} (likely a post-migration second leave); not re-running the capture/roster forfeit.", duplicateId);
                return false;
            }
            finalizedMapEvents.Add(mapEvent, FinalizedMarker);
        }

        // Release before FinalizeEventAux so the mode claim is gone before callbacks can start a later battle.
        if (objectManager.TryGetId(mapEvent, out var mapEventIdForRelease))
            ServerBattleModeArbiter.Release(mapEventIdForRelease);

        return true;
    }

    private void UnmarkFinalized(MapEvent mapEvent)
    {
        lock (finalizedMapEventsLock)
            finalizedMapEvents.Remove(mapEvent);
    }

    // [Server, game thread] Player parties that must keep their encounter through the finalize:
    // a capturing leader enters the settlement-taken flow, and a winning inside defender sits on
    // its vanilla victory menu — the close's Finish + ExitToLast would tear either down.
    private HashSet<string> CollectExcludedPlayerPartyIds(MapEvent mapEvent, MobileParty capturingLeader)
    {
        var excluded = new HashSet<string>();
        if (mapEvent?.AttackerSide == null || mapEvent.DefenderSide == null) return excluded;

        foreach (var party in mapEvent.InvolvedParties)
        {
            bool isCapturingLeader = capturingLeader != null && party?.MobileParty == capturingLeader;
            bool isWinningInsideDefender = mapEvent.IsSiegeAssault
                && mapEvent.BattleState == BattleState.DefenderVictory
                && party?.Side == BattleSideEnum.Defender
                && party.MobileParty?.CurrentSettlement == mapEvent.MapEventSettlement;
            if (!isCapturingLeader && !isWinningInsideDefender) continue;

            if (objectManager.TryGetId(party, out var id)) excluded.Add(id);
        }

        return excluded;
    }

    // [Server, game thread] The winning inside-defender player parties, for the siege-defeated-menu prompt.
    private string[] CollectWinningInsideDefenderPartyIds(MapEvent mapEvent)
    {
        List<string> ids = null;
        foreach (var party in mapEvent.InvolvedParties)
        {
            if (party?.Side != BattleSideEnum.Defender) continue;
            if (party.MobileParty?.CurrentSettlement != mapEvent.MapEventSettlement) continue;
            if (!objectManager.TryGetId(party, out var id)) continue;

            if (ids == null) ids = new List<string>();
            ids.Add(id);
        }

        return ids?.ToArray() ?? Array.Empty<string>();
    }

    private static bool IsAttackerVictory(MapEvent mapEvent)
    {
        return mapEvent.WinningSide == BattleSideEnum.Attacker ||
               mapEvent.BattleState == BattleState.AttackerVictory;
    }

    private void Handle_NetworkMapEventFinalized(MessagePayload<NetworkMapEventFinalized> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (Campaign.Current == null) return;

            // The battle has ended, so clear its recorded mode even when the encounter below is left alone.
            BattleModeRegistry.End(payload.What.MapEventId);

            var mainParty = MobileParty.MainParty;
            var battle = PlayerEncounter.Battle;
            // Close only when the encounter is still on the reply's battle. Otherwise MapEventRegistry.OnClientDestroyed
            // already handled the close, or the reply is for an earlier battle.
            if (battle == null || !objectManager.TryGetId(battle, out var battleId) ||
                battleId != payload.What.MapEventId)
            {
                Logger.Debug("Ignored finalized reply for {MapEventId}", payload.What.MapEventId);
                return;
            }

            // The matching reply must still leave the pending capture choice open.
            if (SiegeCaptureMenuHoldPatch.HoldsLocalCapture(PlayerEncounter.Current, mainParty?.CurrentSettlement))
                return;

            // When this battle ended with the local player captured, the captivity flow owns the UI:
            // PlayerCaptivityClientHandler has switched to the prisoner menu and leaves the encounter
            // itself. Exiting menus here would close the capture screen.
            if (PlayerCaptivity.IsCaptive) return;

            MoveLocalRaidPartyToSettlementGate(mainParty, GetLocalRaidFinalizationSettlement(battle, mainParty));

            if (PlayerEncounter.Current != null)
            {
                // TODO determine force out of settlement
                PlayerEncounter.Finish(true);
            }

            GameMenu.ExitToLast();
        });
    }

    private void MoveRaidAttackersToSettlementGate(MobileParty[] raidAttackers, Settlement settlement)
    {
        if (settlement?.Village == null)
            return;

        foreach (var mobileParty in raidAttackers)
        {
            if (mobileParty == null)
                continue;

            mobileParty.Position = mobileParty.IsCurrentlyAtSea ? settlement.PortPosition : settlement.GatePosition;
            if (mobileParty.CurrentSettlement == settlement)
                settlementInterface.PartyLeaveSettlement(mobileParty);

            using (new AllowedThread())
            {
                mobileParty.SetMoveModeHold();
                mobileParty.ResetNavigationToHold();
            }
            PublishPartyBehaviorUpdate(mobileParty);
        }
    }

    private void MoveLocalRaidPartyToSettlementGate(MobileParty mainParty, Settlement settlement)
    {
        if (mainParty == null || settlement?.Village == null)
            return;

        using (new AllowedThread())
        {
            mainParty.Position = mainParty.IsCurrentlyAtSea ? settlement.PortPosition : settlement.GatePosition;
            if (mainParty.CurrentSettlement == settlement)
                settlementInterface.PartyLeaveSettlement(mainParty);

            mainParty.ResetNavigationToHold();
        }
    }

    private void PublishPartyBehaviorUpdate(MobileParty mobileParty)
    {
        if (!mobilePartyBehaviorSnapshot.TryCreate(
                mobileParty,
                out PartyBehaviorUpdateData data))
            return;

        data.ForcePosition = true;
        data.ResetMovementToHold = true;

        // The gate reset must reach clients before the encounter close allows another map command.
        messageBroker.Publish(this, new PartyBehaviorUpdated(ref data));
    }

    private static MobileParty[] GetRaidAttackerPlayerParties(MapEvent mapEvent)
    {
        if (mapEvent?.IsRaidHostileAction() != true || mapEvent.AttackerSide == null)
            return Array.Empty<MobileParty>();

        return mapEvent.AttackerSide.Parties
            .Select(mapEventParty => mapEventParty.Party?.MobileParty)
            .Where(mobileParty => mobileParty?.IsPlayerParty() == true)
            .ToArray();
    }

    private static Settlement GetLocalRaidFinalizationSettlement(MapEvent battle, MobileParty mainParty)
    {
        var settlement = GetRaidFinalizationSettlement(battle);
        if (settlement != null)
            return settlement;

        if (PlayerEncounter.Current?.ForceRaid == true && mainParty?.CurrentSettlement?.Village != null)
            return mainParty.CurrentSettlement;

        return null;
    }

    private BarterPlayerContext CreateHideoutFinalizeContext(MapEvent mapEvent)
    {
        if (mapEvent.EventType != MapEvent.BattleTypes.Hideout)
            return null;

        var raider = playerManager.GetPlayersOnSide(mapEvent.AttackerSide).FirstOrDefault();
        return raider.Hero == null ? null : new BarterPlayerContext(raider.Hero, raider.Party);
    }

    private static Settlement GetRaidFinalizationSettlement(MapEvent mapEvent)
    {
        if (mapEvent?.IsRaidHostileAction() != true)
            return null;

        if (mapEvent.MapEventSettlement?.Village != null)
            return mapEvent.MapEventSettlement;

        if (mapEvent.DefenderSide?.LeaderParty?.Settlement?.Village != null)
            return mapEvent.DefenderSide.LeaderParty.Settlement;

        if (mapEvent.DefenderSide == null)
            return null;

        foreach (var mapEventParty in mapEvent.DefenderSide.Parties)
        {
            if (mapEventParty.Party?.Settlement?.Village != null)
                return mapEventParty.Party.Settlement;
        }

        return null;
    }
}
