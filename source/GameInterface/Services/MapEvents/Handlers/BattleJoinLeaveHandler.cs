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
using System.Collections.Concurrent;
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
    private readonly ConcurrentDictionary<string, System.Threading.Timer> pendingReplyTimers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> expiredJoinRequestIds = new(StringComparer.Ordinal);
    private int disposed;

    // Strictly longer than the server's two blocking game-thread waits (start + running limit) plus reply margin.
    internal static readonly TimeSpan DefaultClientJoinReplyTimeout =
        TimeSpan.FromTicks(GameThread.BlockingTimeout.Ticks * 2) + TimeSpan.FromSeconds(15);

    internal TimeSpan ClientJoinReplyTimeout { get; set; } = DefaultClientJoinReplyTimeout;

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
        messageBroker.Unsubscribe<PlayerLeaveBattleAttempted>(Handle_PlayerLeaveBattleAttempted);
        messageBroker.Unsubscribe<NetworkRequestLeaveBattle>(Handle_NetworkRequestLeaveBattle);
        messageBroker.Unsubscribe<NetworkPartyLeftBattle>(Handle_NetworkPartyLeftBattle);
        Interlocked.Exchange(ref disposed, 1);
        CancelAllJoinReplyDeadlines();
        expiredJoinRequestIds.Clear();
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

    /// <summary>Opens the join menu deferred until this snapshot, otherwise moves an already-open siege joiner to the encounter.</summary>
    private void OpenSiegeJoinMenuIfNeeded(MapEvent mapEvent)
    {
        var campaign = Campaign.Current;
        var result = siegeJoinMenuDeferralTracker.Consume(mapEvent, campaign?.PlayerEncounter, campaign?.MainParty?.Party);
        if (result == SiegeJoinMenuDeferralResult.None)
        {
            SwitchSiegeJoinerToEncounterIfNeeded(mapEvent);
            return;
        }

        if (result != SiegeJoinMenuDeferralResult.Open)
            return;

        GameMenu.ActivateGameMenu("join_siege_event");
        GameMenu.SwitchToMenu("encounter");
    }

    private static void SwitchSiegeJoinerToEncounterIfNeeded(MapEvent mapEvent)
    {
        if (!mapEvent.IsSiegeStyleJoin())
            return;

        if (MobileParty.MainParty?.MapEvent != mapEvent)
            return;

        if (Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId != "join_siege_event")
            return;

        var encounter = PlayerEncounter.Current;
        if (encounter == null)
            return;

        // Involved-party snapshots can arrive before the encountered party is ready.
        if (encounter._mapEvent == null && encounter._encounteredParty == null)
            return;

        if (encounter.GetBattleOrPlayerMapEvent() != mapEvent)
            return;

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
        if (!joinRequests.TryStart(data.JoiningParty, data.MapEvent, requestId))
        {
            mapEventLogger.DebugMapEvent(data.MapEvent, "Battle join is already pending for PartyId={PartyId}", partyId);
            return;
        }

        mapEventLogger.DebugMapEvent(data.MapEvent, "Requesting server to join battle. PartyId={PartyId}, Side={Side}", partyId, data.Side);

        try
        {
            // On a client, SendAll targets the server (its only connected peer).
            network.SendAll(new NetworkRequestJoinBattle(requestId, mapEventId, partyId, data.Side));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to send battle join request for party {PartyId} and map event {MapEventId}", partyId, mapEventId);
            if (joinRequests.TryComplete(requestId, out var party, out var mapEvent))
            {
                var failedEncounter = PlayerEncounter.Current;
                // JoinBattleInternal still sets _mapEvent and IsJoinedBattle after this handler returns,
                // so queue a local rollback to run once it unwinds on the same unattached encounter.
                GameThread.EnqueueSafe(() =>
                {
                    if (ReferenceEquals(PlayerEncounter.Current, failedEncounter))
                        RollbackUnattachedJoin(party, mapEvent);
                    RefreshOpenJoinMenu();
                }, context: nameof(Handle_PlayerJoinBattleAttempted));
            }
            return;
        }

        if (joinRequests.TryGetWaiting(data.JoiningParty, out _, out var activeRequestId) &&
            string.Equals(activeRequestId, requestId, StringComparison.Ordinal))
        {
            // Only village joins use the client-side deadline; siege joins rely on their own snapshot deferral.
            if (data.MapEvent.IsVillageHostileAction())
                ScheduleJoinReplyDeadline(requestId);
            GameThread.RunSafe(RefreshOpenJoinMenu, context: nameof(RefreshOpenJoinMenu));
        }
    }

    private void Handle_NetworkJoinBattleReply(MessagePayload<NetworkJoinBattleReply> payload)
    {
        if (ModInformation.IsServer) return;

        var reply = payload.What;
        GameThread.RunSafe(() =>
        {
            CancelJoinReplyDeadline(reply.RequestId);
            if (!joinRequests.TryComplete(reply.RequestId, out var party, out var mapEvent))
            {
                // If an expired village join already let the player leave before a late accepted join arrived,
                // request an authoritative leave so the party does not stay attached with no encounter.
                if (!string.IsNullOrEmpty(reply.RequestId) &&
                    expiredJoinRequestIds.TryRemove(reply.RequestId, out _) &&
                    reply.Accepted &&
                    PlayerEncounter.Current == null &&
                    objectManager.TryGetObject<MapEvent>(reply.MapEventId, out var lateMapEvent) &&
                    ReferenceEquals(MobileParty.MainParty?.MapEvent, lateMapEvent))
                {
                    network.SendAll(new NetworkRequestLeaveBattle(reply.PartyId, finishLocalMenus: false, breakSiege: false));
                }
                return;
            }

            try
            {
                if (reply.Accepted) return;

                siegeJoinMenuDeferralTracker.Clear(reply.RequestId);
                Logger.Warning("Server rejected battle join for party {PartyId} and map event {MapEventId}",
                    reply.PartyId, reply.MapEventId);

                RollbackUnattachedJoin(party, mapEvent);
            }
            finally
            {
                RefreshOpenJoinMenu();
            }
        }, context: nameof(Handle_NetworkJoinBattleReply));
    }

    private void ExpirePendingJoinRequest(string requestId)
    {
        if (Volatile.Read(ref disposed) != 0) return;

        GameThread.RunSafe(() =>
        {
            CancelJoinReplyDeadline(requestId);
            if (!joinRequests.TryComplete(requestId, out var party, out var mapEvent)) return;

            expiredJoinRequestIds.TryAdd(requestId, 0);
            Logger.Warning("Timed out waiting for battle join reply for request {RequestId}; restoring join options", requestId);

            // A late authoritative add after this deadline is handled by MapEventSideDataHandler.SwitchVillageMenuToEncounterIfNeeded.
            try
            {
                RollbackUnattachedJoin(party, mapEvent);
            }
            finally
            {
                RefreshOpenJoinMenu();
            }
        }, context: nameof(ExpirePendingJoinRequest));
    }

    private void ScheduleJoinReplyDeadline(string requestId)
    {
        if (Volatile.Read(ref disposed) != 0) return;

        var timer = new System.Threading.Timer(_ => ExpirePendingJoinRequest(requestId), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (!pendingReplyTimers.TryAdd(requestId, timer))
        {
            timer.Dispose();
            return;
        }

        if (Volatile.Read(ref disposed) != 0)
        {
            CancelJoinReplyDeadline(requestId);
            return;
        }

        try
        {
            timer.Change(ClientJoinReplyTimeout, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Completed and disposed before the initial arm ran.
        }
    }

    private void CancelJoinReplyDeadline(string requestId)
    {
        if (!string.IsNullOrEmpty(requestId) && pendingReplyTimers.TryRemove(requestId, out var timer))
            timer.Dispose();
    }

    private void CancelAllJoinReplyDeadlines()
    {
        foreach (var requestId in pendingReplyTimers.Keys)
            CancelJoinReplyDeadline(requestId);
    }

    private static void RollbackUnattachedJoin(PartyBase party, MapEvent mapEvent)
    {
        if (Campaign.Current == null || party == null || mapEvent == null) return;

        var encounter = PlayerEncounter.Current;
        if (!ReferenceEquals(party, PartyBase.MainParty) ||
            party.MapEventSide != null ||
            mapEvent.FindMapEventParty(party) != null ||
            encounter == null ||
            !encounter.IsJoinedBattle ||
            !ReferenceEquals(encounter._mapEvent, mapEvent))
            return;

        PlayerEncounter.LeaveBattle();
        if (Campaign.Current.CurrentMenuContext != null &&
            Campaign.Current.CurrentMenuContext.GameMenu?.StringId != "join_encounter")
            GameMenu.SwitchToMenu("join_encounter");
    }

    private void RefreshOpenJoinMenu()
    {
        var menuContext = Campaign.Current?.CurrentMenuContext;
        if (menuContext?.GameMenu?.StringId == "join_encounter")
            menuOptionsRefresher.RefreshMenuOptions(menuContext);
    }

    /// <summary>[Server] Perform the authoritative join; the native add replicates to all clients.</summary>
    private void Handle_NetworkRequestJoinBattle(MessagePayload<NetworkRequestJoinBattle> payload)
    {
        if (ModInformation.IsClient) return;

        var data = payload.What;
        var requestingPeer = payload.Who as NetPeer;

        // The join and the timeout rejection below claim the one reply the client waits for.
        int replyClaim = 0;
        try
        {
            GameThread.RunSafe(
                () =>
                {
                    if (Interlocked.Exchange(ref replyClaim, 1) != 0) return;

                    bool joined = false;
                    var reservationId = Guid.NewGuid();
                    var reservedControllerId = ReserveJoin(requestingPeer, data.MapEventId, reservationId);
                    try
                    {
                        if (!objectManager.TryGetObjectWithLogging<MapEvent>(data.MapEventId, out var mapEvent)) return;
                        if (!objectManager.TryGetObjectWithLogging<PartyBase>(data.PartyId, out var party)) return;
                        if (!TryGetRequestingPlayer(requestingPeer, party, out _))
                        {
                            Logger.Warning("Ignoring join request: peer does not control party {PartyId}", data.PartyId);
                            return;
                        }

                        if (mapEvent.BattleState != BattleState.None || mapEvent.IsFinalized)
                        {
                            Logger.Warning("Ignoring join request: map event {MapEventId} is already concluded", data.MapEventId);
                            return;
                        }
                        if (party.MapEventSide != null)
                        {
                            Logger.Warning("Ignoring join request: party {PartyId} is already in a map event", data.PartyId);
                            return;
                        }
                        var side = mapEvent.GetMapEventSide(data.Side);
                        if (side == null)
                        {
                            Logger.Warning("Ignoring join request: map event {MapEventId} has no side {Side}", data.MapEventId, data.Side);
                            return;
                        }

                        var mobileParty = party.MobileParty;
                        if (data.Side == BattleSideEnum.Attacker && mapEvent.IsSiegeAssault &&
                            mobileParty?.CurrentSettlement != null && mobileParty.CurrentSettlement == mapEvent.MapEventSettlement)
                        {
                            // The client's vanilla join consequence cannot apply this authoritative exit itself.
                            LeaveSettlementAction.ApplyForParty(mobileParty);
                            if (mobileParty.CurrentSettlement != null) return;
                        }

                        // The setter runs the native MapEventSide.AddPartyInternal on the server (NOT under AllowedThread), so the
                        // AddIntercept publishes the battle-party add and it replicates to every client through the map-event sync.
                        party.MapEventSide = side;
                        joined = mapEvent.FindMapEventParty(party) != null;
                        if (!joined)
                        {
                            Logger.Error("Battle join did not create a MapEventParty for party {PartyId} in map event {MapEventId}",
                                data.PartyId, data.MapEventId);
                            return;
                        }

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
                    finally
                    {
                        if (!joined && reservedControllerId != null)
                            PublishJoinCancelled(requestingPeer, data.MapEventId, reservedControllerId, reservationId);

                        if (requestingPeer != null)
                        {
                            network.Send(requestingPeer, new NetworkJoinBattleReply(
                                data.RequestId,
                                data.MapEventId,
                                data.PartyId,
                                joined));
                        }
                    }
                },
                blocking: true,
                context: nameof(Handle_NetworkRequestJoinBattle));
        }
        catch (TimeoutException)
        {
            // Reject a join that never ran, otherwise the client keeps the request pending and refuses every later join.
            if (Interlocked.Exchange(ref replyClaim, 1) == 0 && requestingPeer != null)
                network.Send(requestingPeer, new NetworkJoinBattleReply(data.RequestId, data.MapEventId, data.PartyId, false));
            throw;
        }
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

        RemovePartyFromBattleAndBroadcast(payload.What.PartyId, payload.What.FinishLocalMenus, payload.Who as NetPeer, payload.What.BreakSiege);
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
                network.SendAll(new NetworkPartyLeftBattle(partyId, leaveSiege, finishLocalMenus));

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
