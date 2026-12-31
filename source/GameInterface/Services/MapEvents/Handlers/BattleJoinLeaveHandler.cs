using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.GameMenus;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using System.Runtime.CompilerServices;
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

    // A new campaign join can be undone once, by its original connection. The map event owns
    // the membership's lifetime, including parties that never request a mission.
    private readonly ConditionalWeakTable<MapEventParty, NetPeer> pendingSiegeDeployments = new();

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
        messageBroker.Subscribe<NetworkSiegeDeploymentResult>(Handle_SiegeDeploymentResult);
        messageBroker.Subscribe<PartyLeftBattleByDiplomacy>(Handle_PartyLeftBattleByDiplomacy);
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
        messageBroker.Unsubscribe<NetworkSiegeDeploymentResult>(Handle_SiegeDeploymentResult);
        messageBroker.Unsubscribe<PartyLeftBattleByDiplomacy>(Handle_PartyLeftBattleByDiplomacy);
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
        var mainParty = campaign?.MainParty;
        if (mainParty == null) return;

        if (!siegeJoinMenuDeferralTracker.TryConsume(mapEvent, campaign.PlayerEncounter, mainParty.Party))
            return;

        // A deferred activation never opened join_siege_event, so open it first. A deferral from the Join click is already in that menu.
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
        if (!joinRequests.TryStart(data.JoiningParty, data.MapEvent, requestId, data.Encounter))
        {
            mapEventLogger.DebugMapEvent(data.MapEvent, "Battle join is already pending for PartyId={PartyId}", partyId);
            return;
        }

        mapEventLogger.DebugMapEvent(data.MapEvent, "Requesting server to join battle. PartyId={PartyId}, Side={Side}", partyId, data.Side);

        // On a client, SendAll targets the server.
        network.SendAll(new NetworkRequestJoinBattle(requestId, mapEventId, partyId, data.Side));
        // Recheck the open menu inline so Help is disabled and Leave hidden while the join is pending.
        GameThread.RunSafe(RefreshOpenJoinMenu, context: nameof(RefreshOpenJoinMenu));
    }

    private void Handle_NetworkJoinBattleReply(MessagePayload<NetworkJoinBattleReply> payload)
    {
        if (ModInformation.IsServer) return;

        var reply = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!joinRequests.TryComplete(reply.RequestId, out var request)) return;

            try
            {
                if (reply.Accepted) return;

                Logger.Warning("Server rejected battle join for party {PartyId} and map event {MapEventId}",
                    reply.PartyId, reply.MapEventId);
                siegeJoinMenuDeferralTracker.Clear();
                RollbackUnattachedJoin(request);
            }
            finally
            {
                RefreshOpenJoinMenu();
            }
        }, context: nameof(Handle_NetworkJoinBattleReply));
    }

    private void RollbackUnattachedJoin(PendingBattleJoin request)
    {
        if (Campaign.Current == null) return;

        var encounter = PlayerEncounter.Current;
        if (!request.IsUnattachedIn(encounter, PartyBase.MainParty)) return;

        if (request.MapEvent.IsSiegeStyleJoin())
            messageBroker.Publish(this, new ShowLocalizedInformation(JoinEncounterConditionPatch.SiegeBusyTooltip));

        // Reset the encounter by hand, because vanilla LeaveBattle acts on the party's current battle, which may belong to another encounter.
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

        if (payload.Who is not NetPeer requestingPeer) return;

        var data = payload.What;
        int replyClaim = 0;

        bool TryClaimReply() => Interlocked.CompareExchange(ref replyClaim, 1, 0) == 0;

        void Reply(bool accepted) => network.Send(requestingPeer,
            new NetworkJoinBattleReply(data.RequestId, data.MapEventId, data.PartyId, accepted));

        try
        {
            GameThread.RunSafe(JoinOnGameThread, blocking: true, context: nameof(Handle_NetworkRequestJoinBattle));
        }
        finally
        {
            // The deadline can reject the request until the game-thread join claims the reply.
            if (TryClaimReply()) Reply(false);
        }

        void JoinOnGameThread()
        {
            var reservationId = Guid.NewGuid();
            var reservedControllerId = ReserveJoin(requestingPeer, data.MapEventId, reservationId);
            bool committed = false;
            bool joined = false;
            try
            {
                // Claim the reply before the settlement exit or side set so neither can race a deadline rejection.
                committed = TryClaimReply();
                if (!committed) return;

                if (!TryResolveJoin(requestingPeer, data, out var mapEvent, out var party, out var side)) return;

                joined = TryApplyJoin(data, mapEvent, party, side);
                if (!joined) return;

                CompleteServerJoin(requestingPeer, data, mapEvent, party);
            }
            finally
            {
                if (!joined && reservedControllerId != null)
                    PublishJoinCancelled(requestingPeer, data.MapEventId, reservedControllerId, reservationId);
                if (committed) Reply(joined);
            }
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

        // The general encounter menu can still be open when a walls battle moves into the keep.
        if (mapEvent.IsClosedToNewParties())
        {
            Logger.Warning("Ignoring join request: {PartyId} on {Side} of {MapEventId}, keep={Keep}, ambush={Ambush}",
                data.PartyId, data.Side, data.MapEventId, mapEvent.IsSiegeKeepStage(), mapEvent.IsSiegeAmbush);
            return false;
        }

        var siege = mapEvent.MapEventSettlement?.SiegeEvent;
        if (siege != null && mapEvent.IsSiegeStyleJoin() && mapEvent.ContainsPlayerParty())
        {
            var siegeSide = data.Side == mapEvent.CampSide() ? BattleSideEnum.Attacker : BattleSideEnum.Defender;
            if (!mapEvent.CanJoinSiegeFromMap() || !siege.CanPartyJoinSide(party, siegeSide))
            {
                Logger.Warning("Ignoring join request: {PartyId} cannot join {Side} of {MapEventId}, siege side={SiegeSide}, calculated={Calculated}, naval={Naval}",
                    data.PartyId, data.Side, data.MapEventId, siegeSide, mapEvent.HasCalculatedResults(), mapEvent.IsNavalMapEvent);
                return false;
            }
        }

        side = mapEvent.GetMapEventSide(data.Side);
        if (side == null)
        {
            Logger.Warning("Ignoring join request: map event {MapEventId} has no side {Side}", data.MapEventId, data.Side);
            return false;
        }

        return true;
    }

    private static bool TryApplyJoin(NetworkRequestJoinBattle data, MapEvent mapEvent, PartyBase party, MapEventSide side)
    {
        if (!TryLeaveBesiegedSettlement(party, data.Side, mapEvent))
        {
            Logger.Warning("Battle join could not leave the settlement for party {PartyId} in siege {MapEventId}",
                data.PartyId, data.MapEventId);
            return false;
        }

        // The native setter publishes the membership through AddIntercept. Run it with patches active.
        party.MapEventSide = side;
        if (mapEvent.FindMapEventParty(party) == null)
        {
            Logger.Error("Battle join did not create a MapEventParty for party {PartyId} in map event {MapEventId}",
                data.PartyId, data.MapEventId);
            return false;
        }

        return true;
    }

    private static bool TryLeaveBesiegedSettlement(PartyBase party, BattleSideEnum side, MapEvent mapEvent)
    {
        var mobileParty = party.MobileParty;
        var attackerInsideSettlement = side == BattleSideEnum.Attacker && mapEvent.IsSiegeAssault &&
            mobileParty?.CurrentSettlement != null && mobileParty.CurrentSettlement == mapEvent.MapEventSettlement;
        if (!attackerInsideSettlement) return true;

        // The client's vanilla join consequence cannot apply this authoritative exit itself.
        LeaveSettlementAction.ApplyForParty(mobileParty);
        return mobileParty.CurrentSettlement == null;
    }

    private void CompleteServerJoin(NetPeer requestingPeer, NetworkRequestJoinBattle data, MapEvent mapEvent, PartyBase party)
    {
        if (mapEvent.IsSiegeAssault)
            pendingSiegeDeployments.Add(mapEvent.FindMapEventParty(party), requestingPeer);

        // Vanilla JoinBattleInternal assigns this locally; accepted joins must replicate it instead.
        if (mapEvent.IsSiegeStyleJoin() && data.Side == mapEvent.CampSide() && party.MobileParty != null)
            party.MobileParty.BesiegerCamp = mapEvent.MapEventSettlement?.SiegeEvent?.BesiegerCamp;

        // Removal temporarily promotes a remaining party; put the persistent besieger back when it rejoins.
        siegeMapEventLeaderReconciler.RestoreAfterJoin(mapEvent, party);

        if (mapEvent.IsVillageHostileAction() && data.Side == BattleSideEnum.Attacker)
            MapEventHostileActionConsequences.Apply(mapEvent, party, "village hostile action attacker join");

        // The original mode broadcast predates this join. Replay it after the party add so the joining
        // client applies membership first and rebuilds its encounter menu with the authoritative mode.
        if (ServerBattleModeArbiter.TryGetMode(data.MapEventId, out var mode))
            network.Send(requestingPeer, new NetworkBattleModeSet(data.MapEventId, (int)mode));

        // Send the simulation after the membership so the joiner's party is in the scoreboard.
        if (mapEvent.BattleObserver is ForwardingBattleObserver && !mapEvent.IsUnsupportedMultiPlayerHostileAction())
            network.SendAll(new NetworkOpenBattleSimulation(data.MapEventId));
    }

    private void Handle_SiegeDeploymentResult(MessagePayload<NetworkSiegeDeploymentResult> payload)
    {
        if (ModInformation.IsClient || payload.Who is not NetPeer peer) return;

        // This runs on the same queue as mission leave, before departure can release the result.
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetPlayer(peer, out var player) ||
                !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party) ||
                !objectManager.TryGetObjectWithLogging<MapEvent>(payload.What.MapEventId, out var battle)) return;
            if (party.MapEvent != battle || battle.FindMapEventParty(party.Party) is not { } member) return;
            if (!pendingSiegeDeployments.TryGetValue(member, out var joiningPeer) || joiningPeer != peer) return;

            pendingSiegeDeployments.Remove(member);
            if (payload.What.Accepted) return;
            if (!objectManager.TryGetIdWithLogging(party.Party, out var partyId)) return;
            RemovePartyFromBattleAndBroadcast(partyId, requestingPeer: peer);
        });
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
                bool leaveSiege = party.LeavesSiegeWithBattle(breakSiege);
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

    /// <summary>[Server] Announce a player party that a diplomatic change removed from a running battle.</summary>
    private void Handle_PartyLeftBattleByDiplomacy(MessagePayload<PartyLeftBattleByDiplomacy> payload)
    {
        var party = payload.What.Party;
        if (!objectManager.TryGetIdWithLogging(party, out var partyId)) return;

        network.SendAll(new NetworkPartyLeftBattle(partyId));

        // The player's pending mission join must not hold up the battle's conclusion.
        if (!objectManager.TryGetIdWithLogging(payload.What.Battle, out var mapEventId)) return;
        if (!playerManager.TryGetPlayer(party.MobileParty, out var player)) return;
        messageBroker.Publish(this, new BattleJoinCancelled(mapEventId, player.ControllerId));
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
        if (!playerManager.TryGetPlayer(requestingPeer, out var player))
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

            // Drop the raid from the encounter before the settlement-leave reply calls PlayerEncounter.Finish, otherwise
            // FinishPrefix blocks that Finish to protect the live raid.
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
