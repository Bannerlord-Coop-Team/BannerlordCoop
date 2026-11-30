using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.GameMenus;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// Owns a party joining or leaving a battle without ending it (split out of <see cref="BattleHandler"/>). A client
/// bridges its join/leave to a server request; the server performs it authoritatively and, for a single-party
/// removal that does not auto-replicate, broadcasts it. Also applies the server's involved-party snapshot on the
/// client (troop-upgrade tracking + position snap). The server-side involved-parties broadcast and the player-count
/// fast-forward bookkeeping stay in <see cref="BattleHandler"/> because they drive time control.
/// </summary>
internal class BattleJoinLeaveHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleJoinLeaveHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly ISiegeEventInterface siegeEventInterface;
    private readonly ISiegeMapEventLeaderReconciler siegeMapEventLeaderReconciler;
    private readonly ISiegeJoinMenuDeferralTracker siegeJoinMenuDeferralTracker;
    private readonly IBattleJoinRequestTracker joinRequests;
    private readonly IMenuOptionsRefresher menuOptionsRefresher;

    public BattleJoinLeaveHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        IMapEventLogger mapEventLogger,
        IMapEventInitializationBarrier initializationBarrier,
        ISiegeEventInterface siegeEventInterface,
        ISiegeMapEventLeaderReconciler siegeMapEventLeaderReconciler,
        ISiegeJoinMenuDeferralTracker siegeJoinMenuDeferralTracker,
        IBattleJoinRequestTracker joinRequests,
        IMenuOptionsRefresher menuOptionsRefresher)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.mapEventLogger = mapEventLogger;
        this.initializationBarrier = initializationBarrier;
        this.siegeEventInterface = siegeEventInterface;
        this.siegeMapEventLeaderReconciler = siegeMapEventLeaderReconciler;
        this.siegeJoinMenuDeferralTracker = siegeJoinMenuDeferralTracker;
        this.joinRequests = joinRequests;
        this.menuOptionsRefresher = menuOptionsRefresher;

        messageBroker.Subscribe<NetworkAddInvolvedParties>(Handle_NetworkAddInvolvedParties);
        messageBroker.Subscribe<PlayerJoinBattleAttempted>(Handle_PlayerJoinBattleAttempted);
        messageBroker.Subscribe<NetworkRequestJoinBattle>(Handle_NetworkRequestJoinBattle);
        messageBroker.Subscribe<NetworkJoinBattleReply>(Handle_NetworkJoinBattleReply);
        messageBroker.Subscribe<MapEventReplicaDestroyed>(Handle_MapEventReplicaDestroyed);
        messageBroker.Subscribe<PlayerLeaveBattleAttempted>(Handle_PlayerLeaveBattleAttempted);
        messageBroker.Subscribe<NetworkRequestLeaveBattle>(Handle_NetworkRequestLeaveBattle);
        messageBroker.Subscribe<NetworkPartyLeftBattle>(Handle_NetworkPartyLeftBattle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkAddInvolvedParties>(Handle_NetworkAddInvolvedParties);
        messageBroker.Unsubscribe<PlayerJoinBattleAttempted>(Handle_PlayerJoinBattleAttempted);
        messageBroker.Unsubscribe<NetworkRequestJoinBattle>(Handle_NetworkRequestJoinBattle);
        messageBroker.Unsubscribe<NetworkJoinBattleReply>(Handle_NetworkJoinBattleReply);
        messageBroker.Unsubscribe<MapEventReplicaDestroyed>(Handle_MapEventReplicaDestroyed);
        messageBroker.Unsubscribe<PlayerLeaveBattleAttempted>(Handle_PlayerLeaveBattleAttempted);
        messageBroker.Unsubscribe<NetworkRequestLeaveBattle>(Handle_NetworkRequestLeaveBattle);
        messageBroker.Unsubscribe<NetworkPartyLeftBattle>(Handle_NetworkPartyLeftBattle);
        joinRequests.Clear();
        siegeJoinMenuDeferralTracker.Clear();
    }

    private void Handle_NetworkAddInvolvedParties(MessagePayload<NetworkAddInvolvedParties> payload)
    {
        if (ModInformation.IsServer)
            return;

        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            try
            {
                // The campaign can tear down (exit to menu, disconnect, save load) between
                // enqueuing this and the main thread draining it; bail before touching
                // campaign state (the position snap below dereferences Campaign.Current).
                if (Campaign.Current == null)
                    return;

                if (!objectManager.TryGetObjectWithLogging<MapEvent>(message.MapEventId, out var mapEvent))
                    return;

                mapEventLogger.DebugMapEvent(mapEvent, "Handling network add involved parties. Party count: {MapEventPartyCount}", message.MapEventPartyIds.Length);

                var trackParties = !initializationBarrier.IsPending(mapEvent);
                initializationBarrier.RunAfterCommit(mapEvent,
                    () => ApplyInvolvedParties(mapEvent, message, trackParties));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkAddInvolvedParties));
            }
        });
    }

    private void ApplyInvolvedParties(MapEvent mapEvent, NetworkAddInvolvedParties message, bool trackParties)
    {
        try
        {
            var positions = message.Positions;
            using (new AllowedThread())
            {
                if (trackParties)
                    mapEvent.TroopUpgradeTracker._mapEventParties.Clear();

                for (int i = 0; i < message.MapEventPartyIds.Length; i++)
                {
                    var mapEventPartyId = message.MapEventPartyIds[i];
                    if (!objectManager.TryGetObjectWithLogging<MapEventParty>(mapEventPartyId, out var mapEventParty))
                        continue;

                    if (trackParties)
                        mapEvent.TroopUpgradeTracker.AddParty(mapEventParty);
                    var mobileParty = mapEventParty.Party.MobileParty;
                    if (mobileParty != null && positions != null && i < positions.Length)
                        mobileParty.Position = positions[i];
                }
            }

            OpenSiegeJoinMenuIfNeeded(mapEvent);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to apply {Message}", nameof(NetworkAddInvolvedParties));
        }
    }

    /// <summary>Opens the siege join menu deferred for this encounter until the snapshot arrived.</summary>
    private void OpenSiegeJoinMenuIfNeeded(MapEvent mapEvent)
    {
        var campaign = Campaign.Current;
        var result = siegeJoinMenuDeferralTracker.Consume(mapEvent, campaign?.PlayerEncounter, campaign?.MainParty?.Party);
        if (result != SiegeJoinMenuDeferralResult.Open)
            return;

        if (campaign.CurrentMenuContext?.GameMenu?.StringId != "join_siege_event")
            GameMenu.ActivateGameMenu("join_siege_event");
        GameMenu.SwitchToMenu("encounter");
    }

    /// <summary>[Client] Bridge the local player's battle join to a server request.</summary>
    private void Handle_PlayerJoinBattleAttempted(MessagePayload<PlayerJoinBattleAttempted> payload)
    {
        if (ModInformation.IsServer) return;

        var data = payload.What;

        if (!objectManager.TryGetIdWithLogging(data.MapEvent, out var mapEventId)) return;
        if (!objectManager.TryGetIdWithLogging(data.JoiningParty, out var partyId)) return;

        var requestId = Guid.NewGuid().ToString();
        if (!joinRequests.TryStart(data.JoiningParty, data.MapEvent, requestId, PlayerEncounter.Current))
        {
            mapEventLogger.DebugMapEvent(data.MapEvent, "Battle join is already pending for PartyId={PartyId}", partyId);
            return;
        }

        mapEventLogger.DebugMapEvent(data.MapEvent, "Requesting server to join battle. PartyId={PartyId}, Side={Side}", partyId, data.Side);

        // On a client, SendAll targets the server.
        network.SendAll(new NetworkRequestJoinBattle(requestId, mapEventId, partyId, data.Side));
        GameThread.RunSafe(RefreshOpenJoinMenu, context: nameof(RefreshOpenJoinMenu));
    }

    private void Handle_NetworkJoinBattleReply(MessagePayload<NetworkJoinBattleReply> payload)
    {
        if (ModInformation.IsServer) return;

        var reply = payload.What;
        GameThread.RunSafe(() =>
        {
            if (reply.AwaitingAttachment)
            {
                if (joinRequests.TryAcceptProvisionally(reply.RequestId))
                    RefreshOpenJoinMenu();
                return;
            }

            if (CompleteJoinRequest(reply.RequestId, reply.Accepted) && !reply.Accepted)
            {
                Logger.Warning("Server rejected battle join for party {PartyId} and map event {MapEventId}",
                    reply.PartyId, reply.MapEventId);
            }
        }, context: nameof(Handle_NetworkJoinBattleReply));
    }

    private bool CompleteJoinRequest(string requestId, bool accepted)
    {
        if (!joinRequests.TryComplete(requestId, out var request))
            return false;

        try
        {
            if (!accepted) RollbackUnattachedJoin(request);
        }
        finally
        {
            RefreshOpenJoinMenu();
        }

        return true;
    }

    private void Handle_MapEventReplicaDestroyed(MessagePayload<MapEventReplicaDestroyed> payload)
    {
        GameThread.RunSafe(() =>
        {
            var party = Campaign.Current?.MainParty?.Party;
            var mapEvent = payload.What.MapEvent;
            if (party == null || !joinRequests.TryCancelForBattle(party, mapEvent)) return;

            Logger.Warning("Released pending battle join for {MapEventId} after its replica was destroyed", mapEvent.StringId);
            siegeJoinMenuDeferralTracker.Clear();
            RefreshOpenJoinMenu();
        }, context: nameof(Handle_MapEventReplicaDestroyed));
    }

    private void RollbackUnattachedJoin(PendingBattleJoin request)
    {
        siegeJoinMenuDeferralTracker.Clear();
        if (Campaign.Current == null) return;

        var party = request.Party;
        var mapEvent = request.MapEvent;
        var encounter = request.Encounter;
        if (!ReferenceEquals(party, PartyBase.MainParty) ||
            ReferenceEquals(party.MapEvent, mapEvent) ||
            mapEvent.FindMapEventParty(party) != null ||
            encounter == null || !ReferenceEquals(PlayerEncounter.Current, encounter) ||
            !encounter.IsJoinedBattle ||
            !ReferenceEquals(encounter._mapEvent, mapEvent))
            return;

        // Vanilla LeaveBattle operates on the party's current battle, which may be a different encounter.
        encounter.IsJoinedBattle = false;
        encounter._mapEvent = null;
        var menuContext = Campaign.Current.CurrentMenuContext;
        if (menuContext != null && !IsJoinMenu(menuContext.GameMenu?.StringId))
            GameMenu.SwitchToMenu("join_encounter");
    }

    private void RefreshOpenJoinMenu()
    {
        var menuContext = Campaign.Current?.CurrentMenuContext;
        if (IsJoinMenu(menuContext?.GameMenu?.StringId))
            menuOptionsRefresher.RefreshMenuOptions(menuContext);
    }

    private static bool IsJoinMenu(string menuId) =>
        menuId is "join_encounter" or "join_siege_event";

    /// <summary>[Server] Perform the authoritative join; the native add replicates to all clients.</summary>
    private void Handle_NetworkRequestJoinBattle(MessagePayload<NetworkRequestJoinBattle> payload)
    {
        if (ModInformation.IsClient) return;

        var data = payload.What;
        var requestingPeer = payload.Who as NetPeer;

        var claim = new JoinClaim();

        void SendCorrectionWhenReady()
        {
            if (claim.SignalCorrectionReady())
                network.Send(requestingPeer, new NetworkJoinBattleReply(data.RequestId, data.MapEventId, data.PartyId, false));
        }

        try
        {
            GameThread.RunSafe(() => TryJoinBattle(requestingPeer, data, claim, SendCorrectionWhenReady),
                blocking: true, context: nameof(Handle_NetworkRequestJoinBattle));
        }
        finally
        {
            if (requestingPeer != null)
            {
                var result = claim.ClaimAtReceiverExit();
                bool awaitingAttachment = result == JoinDecision.Committed;
                bool accepted = awaitingAttachment || result == JoinDecision.Attached;
                network.Send(requestingPeer, new NetworkJoinBattleReply(
                    data.RequestId, data.MapEventId, data.PartyId, accepted, awaitingAttachment));

                if (awaitingAttachment)
                    SendCorrectionWhenReady();
            }
        }
    }

    private void TryJoinBattle(NetPeer requestingPeer, NetworkRequestJoinBattle data, JoinClaim claim, Action sendCorrection)
    {
        if (claim.IsRejected) return;

        var reservationId = Guid.NewGuid();
        string reservedControllerId = null;
        bool joined = false;
        try
        {
            reservedControllerId = ReserveJoin(requestingPeer, data.MapEventId, reservationId);
            if (!TryResolveJoin(requestingPeer, data, out var mapEvent, out var party, out var side)) return;
            // Once the deadline commits to rejection, no native join side effects may run.
            if (!claim.TryCommit()) return;

            joined = TryAttachToBattle(party, side, mapEvent, data);
            if (claim.FinishAttach(joined)) sendCorrection();
            if (!joined) return;

            CompleteServerJoin(requestingPeer, data, mapEvent, party);
        }
        finally
        {
            if (!joined && reservedControllerId != null)
                PublishJoinCancelled(requestingPeer, data.MapEventId, reservedControllerId, reservationId);
        }
    }

    private bool TryResolveJoin(NetPeer requestingPeer, NetworkRequestJoinBattle data,
        out MapEvent mapEvent, out PartyBase party, out MapEventSide side)
    {
        party = null;
        side = null;
        if (!objectManager.TryGetObjectWithLogging(data.MapEventId, out mapEvent)) return false;
        if (!objectManager.TryGetObjectWithLogging(data.PartyId, out party)) return false;
        if (!TryGetRequestingPlayer(requestingPeer, party, out _))
        {
            Logger.Warning("Ignoring join request: peer does not control party {PartyId}", data.PartyId);
            return false;
        }

        if (mapEvent.BattleState != BattleState.None || mapEvent.IsFinalized)
        {
            Logger.Warning("Ignoring join request: map event {MapEventId} is already concluded", data.MapEventId);
            return false;
        }
        if (party.MapEventSide != null)
        {
            Logger.Warning("Ignoring join request: party {PartyId} is already in a map event", data.PartyId);
            return false;
        }

        side = mapEvent.GetMapEventSide(data.Side);
        if (side != null) return true;
        Logger.Warning("Ignoring join request: map event {MapEventId} has no side {Side}", data.MapEventId, data.Side);
        return false;
    }

    private static bool TryAttachToBattle(PartyBase party, MapEventSide side, MapEvent mapEvent, NetworkRequestJoinBattle data)
    {
        try
        {
            AttachToBattle(party, side, mapEvent);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Native battle join failed for party {PartyId} in map event {MapEventId}",
                data.PartyId, data.MapEventId);
        }

        if (!ReferenceEquals(party.MapEventSide, side)) return false;
        if (mapEvent.FindMapEventParty(party) != null) return true;

        // The native setter writes the side before adding its entry. Native removal requires that entry.
        party._mapEventSide = null;
        return false;
    }

    private void CompleteServerJoin(NetPeer requestingPeer, NetworkRequestJoinBattle data, MapEvent mapEvent, PartyBase party)
    {
        // Vanilla JoinBattleInternal assigns this locally; accepted joins must replicate it instead.
        if (mapEvent.IsSiegeAssault && data.Side == BattleSideEnum.Attacker && party.MobileParty != null)
            party.MobileParty.BesiegerCamp = mapEvent.MapEventSettlement?.SiegeEvent?.BesiegerCamp;

        // Removal temporarily promotes a remaining party; put the persistent besieger back when it rejoins.
        siegeMapEventLeaderReconciler.RestoreAfterJoin(mapEvent, party);

        if (mapEvent.IsVillageHostileAction() && data.Side == BattleSideEnum.Attacker)
            MapEventHostileActionConsequences.Apply(mapEvent, party, "village hostile action attacker join");

        // The original mode broadcast predates this join. Replay it after the party add so the joining
        // client applies membership first and rebuilds its encounter menu with the authoritative mode.
        if (requestingPeer != null && ServerBattleModeArbiter.TryGetMode(data.MapEventId, out var mode))
            network.Send(requestingPeer, new NetworkBattleModeSet(data.MapEventId, (int)mode));

        // If this battle is being auto-resolved, pull the joiner into the simulation instead of leaving it stuck in
        // the encounter menu. A ForwardingBattleObserver on the event means a server-driven simulation is running.
        // Sent after the add above so the joiner applies the replicated battle-party add (and so builds its own
        // party into its scoreboard) before this open arrives; the simulation handler then opens it as a spectator.
        if (mapEvent.BattleObserver is ForwardingBattleObserver && !mapEvent.IsUnsupportedMultiPlayerHostileAction())
            network.SendAll(new NetworkOpenBattleSimulation(data.MapEventId));
    }

    private static void AttachToBattle(PartyBase party, MapEventSide side, MapEvent mapEvent)
    {
        var mobileParty = party.MobileParty;
        if (side.MissionSide == BattleSideEnum.Attacker && mapEvent.IsSiegeAssault &&
            mobileParty?.CurrentSettlement != null && mobileParty.CurrentSettlement == mapEvent.MapEventSettlement)
        {
            // The client's vanilla join consequence cannot apply this authoritative exit itself.
            LeaveSettlementAction.ApplyForParty(mobileParty);
            if (mobileParty.CurrentSettlement != null) return;
        }

        // The native setter publishes the membership through AddIntercept. Run it with patches active.
        party.MapEventSide = side;
    }

    /// <summary>Coordinates the server deadline with native attachment and any follow-up correction.</summary>
    private sealed class JoinClaim
    {
        private int decision = (int)JoinDecision.Waiting;
        private int correctionSignals;

        public bool IsRejected => Volatile.Read(ref decision) == (int)JoinDecision.Rejected;

        public bool TryCommit() => Change(JoinDecision.Waiting, JoinDecision.Committed) == JoinDecision.Waiting;

        public bool FinishAttach(bool joined)
        {
            var result = joined ? JoinDecision.Attached : JoinDecision.Rejected;
            var prior = Change(JoinDecision.Committed, result);
            return !joined && prior == JoinDecision.ProvisionalAcceptance;
        }

        public JoinDecision ClaimAtReceiverExit()
        {
            Change(JoinDecision.Waiting, JoinDecision.Rejected);
            return Change(JoinDecision.Committed, JoinDecision.ProvisionalAcceptance);
        }

        // A correction needs both an attachment failure and a queued provisional acceptance.
        public bool SignalCorrectionReady() => Interlocked.Increment(ref correctionSignals) == 2;

        private JoinDecision Change(JoinDecision expected, JoinDecision next) =>
            (JoinDecision)Interlocked.CompareExchange(ref decision, (int)next, (int)expected);
    }

    private enum JoinDecision
    {
        Waiting,
        Committed,
        Attached,
        Rejected,
        ProvisionalAcceptance
    }

    /// <summary>[Client] Bridge a joiner's leave to a server request; [Server] perform it directly.</summary>
    private void Handle_PlayerLeaveBattleAttempted(MessagePayload<PlayerLeaveBattleAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.LeavingParty, out var partyId)) return;

        if (ModInformation.IsServer)
            RemovePartyFromBattleAndBroadcast(partyId, payload.What.FinishLocalMenus, payload.Who as NetPeer, payload.What.BreakSiege);
        else
            network.SendAll(new NetworkRequestLeaveBattle(partyId, payload.What.FinishLocalMenus, payload.What.BreakSiege));
    }

    /// <summary>[Server] A client asked to leave a battle without ending it.</summary>
    private void Handle_NetworkRequestLeaveBattle(MessagePayload<NetworkRequestLeaveBattle> payload)
    {
        if (ModInformation.IsClient) return;

        RemovePartyFromBattleAndBroadcast(
            payload.What.PartyId,
            payload.What.FinishLocalMenus,
            payload.Who as NetPeer,
            payload.What.BreakSiege);
    }

    // Single-party removal does not auto-replicate (RemovePartyInternal uses RemoveAt, bypassing the
    // collection sync), so remove authoritatively and broadcast the removal explicitly. A client that broke
    // its siege camp waits for that broadcast to finish its menus, so an expired leave is queued again.
    private void RemovePartyFromBattleAndBroadcast(
        string partyId,
        bool finishLocalMenus = true,
        NetPeer requestingPeer = null,
        bool breakSiege = false)
    {
        GameThread.RunCleanupSafe(
            () =>
            {
                if (!objectManager.TryGetObjectWithLogging<PartyBase>(partyId, out var party)) return;

                var mapEvent = party.MapEvent;
                bool leaveSiege = IsBesiegerInSiegeBattle(party, breakSiege);
                ApplyAuthoritativeLeave(party);
                // Preserve the client's PlayerSiege reference until its explicit cleanup runs.
                network.SendAll(new NetworkPartyLeftBattle(
                    partyId,
                    leaveSiege,
                    finishLocalMenus));

                if (leaveSiege && party.MobileParty?.BesiegerCamp != null)
                    party.MobileParty.BesiegerCamp = null;

                if (mapEvent != null &&
                    objectManager.TryGetId(mapEvent, out var mapEventId) &&
                    TryGetRequestingPlayer(requestingPeer, party, out var controllerId))
                {
                    messageBroker.Publish(
                        requestingPeer,
                        new BattleJoinCancelled(mapEventId, controllerId));
                }
            },
            context: nameof(RemovePartyFromBattleAndBroadcast));
    }

    /// <summary>[Client] Apply a joiner's removal from its map event side.</summary>
    private void Handle_NetworkPartyLeftBattle(MessagePayload<NetworkPartyLeftBattle> payload)
    {
        var message = payload.What;

        GameThread.RunSafe(
            () =>
            {
                if (Campaign.Current == null) return;
                if (!objectManager.TryGetObjectWithLogging<PartyBase>(message.PartyId, out var party)) return;

                ApplyNetworkLeave(
                    party,
                    message.LeaveSiege,
                    message.FinishLocalMenus);
            },
            context: nameof(Handle_NetworkPartyLeftBattle));
    }

    // Authoritative campaign logic runs with patches live so removal, finalization, and replication stay ordered.
    private void ApplyAuthoritativeLeave(PartyBase party)
    {
        if (party.MapEventSide != null)
            party.MapEventSide = null;

        var mobileParty = party.MobileParty;
        if (mobileParty == null) return;

        // Player-owned AI changes are normally accepted only through the client behavior channel. This
        // leave is already server-authoritative, so clear the engage and navigation state locally first,
        // then publish the resulting snapshot before the leave broadcast.
        using (new AllowedThread())
        {
            mobileParty.SetMoveModeHold();
            mobileParty.ResetNavigationToHold();
        }

        messageBroker.Publish(mobileParty, new PartyBehaviorChangeAttempted(mobileParty));
    }

    private string ReserveJoin(NetPeer requestingPeer, string mapEventId, Guid reservationId)
    {
        if (requestingPeer == null || !playerManager.TryGetPlayer(requestingPeer, out var player))
            return null;

        messageBroker.Publish(requestingPeer,
            new BattleJoinAccepted(mapEventId, player.ControllerId, reservationId));
        return player.ControllerId;
    }

    private void PublishJoinCancelled(
        NetPeer requestingPeer,
        string mapEventId,
        string controllerId,
        Guid reservationId)
    {
        messageBroker.Publish(
            requestingPeer,
            new BattleJoinCancelled(mapEventId, controllerId, reservationId));
    }

    private bool TryGetRequestingPlayer(
        NetPeer requestingPeer,
        PartyBase party,
        out string controllerId)
    {
        controllerId = null;
        if (requestingPeer == null ||
            !playerManager.TryGetPlayer(requestingPeer, out var player) ||
            !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty) ||
            !ReferenceEquals(playerParty.Party, party))
        {
            return false;
        }

        controllerId = player.ControllerId;
        return true;
    }

    private static bool IsBesiegerInSiegeBattle(PartyBase party, bool breakSiege)
    {
        return (party.MapEvent?.IsSiegeAssault == true && party.Side == BattleSideEnum.Attacker) ||
            (breakSiege && party.MapEvent?.IsSallyOut == true && party.Side == BattleSideEnum.Defender);
    }

    // Apply the received removal under AllowedThread and close this client's encounter UI when appropriate.
    private void ApplyNetworkLeave(PartyBase party, bool leaveSiege, bool finishLocalMenus)
    {
        using (new AllowedThread())
        {
            var mapEvent = party.MapEvent;
            bool isSiegeAssault = mapEvent?.IsSiegeAssault == true;
            var siegeSettlement = mapEvent?.MapEventSettlement;
            bool isMainParty = party == PartyBase.MainParty;
            var mobileParty = party.MobileParty;
            var tracker = isMainParty ? mapEvent?.TroopUpgradeTracker : null;

            if (party.MapEventSide != null)
                party.MapEventSide = null;

            // The server-approved departure releases this encounter without finalizing the continuing raid.
            if (isMainParty && mapEvent.IsRaidHostileAction() && PlayerEncounter.Battle == mapEvent)
                PlayerEncounter.Current._mapEvent = null;

            // Vanilla discards the client's tracker when its MainParty leaves, but the server's registered tracker stays live.
            if (tracker != null && mapEvent?.IsFinalized == false && mapEvent.TroopUpgradeTracker == null)
            {
                mapEvent.TroopUpgradeTracker = tracker;
                tracker._mapEventParties.Clear();
            }

            if (leaveSiege && mobileParty?.BesiegerCamp != null)
                mobileParty.BesiegerCamp = null;

            if (isMainParty && finishLocalMenus)
            {
                if (leaveSiege || isSiegeAssault)
                {
                    siegeEventInterface.FinishLocalPlayerSiegeLeave(
                        siegeSettlement,
                        forcePlayerOutFromSettlement: false);
                }
                else if (PlayerEncounter.Current != null)
                {
                    PlayerEncounter.Finish(false);
                    mobileParty?.SetMoveModeHold();
                    mobileParty?.ResetNavigationToHold();
                }
            }

            if (leaveSiege && isMainParty)
                mobileParty?.SetMoveModeHold();
        }
    }
}
