using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Missions.Messages;
using Missions.Hideouts;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace Missions.Battles;

/// <summary>
/// Server-authoritative election of the battle host (and successor order) for a field battle, plus the
/// client-side receipt of that assignment. Lives in the Missions stack and runs on both sides because
/// MissionModule is registered into the client and the server containers.
/// <para>
/// Client: on entering a battle (<see cref="PlayerEnteredBattle"/>) it only requests its OWN troop reserves
/// (<see cref="NetworkRequestBattleReserves"/>) so they feed its suppliers during the scene load; once the
/// mission has FINISHED LOADING (<see cref="BattleMissionReady"/>, published by
/// <c>CoopBattleController.AfterStart</c>) it asks the server to elect via
/// <see cref="NetworkRequestBattleHost"/>, and stores the reply (<see cref="NetworkBattleHostAssigned"/>).
/// Server: the first MISSION-READY client becomes the battle's host (BR-010), except in a hideout, where ready
/// clients wait for the assault leader to host unless it leaves or is not ready within 90 s. When the server lists preferred
/// hosts (<see cref="IPreferredBattleHosts"/>) the election is held by <see cref="IPreferredBattleHostHold"/> up to
/// <see cref="PreferredHostWait"/> while a higher ranked listed player is still loading, then the best ranked ready
/// player wins. Later ready clients
/// join the successor line in mission-ready order, listed ones first by rank (BR-013), except in a hideout, where it
/// follows the hideout state ready requests, so migration promotes
/// the next in that line still in the mission. The unowned (NPC) reserves are issued to the elected host
/// together with the election, and every ready client's reply includes its sides with explicit empties so
/// its spawn sizing can proceed. The result is cached, so a duplicate request just re-confirms, and every
/// change is broadcast to all clients.
/// The server also supports an explicitly non-withdrawing absence: that member is marked absent so its
/// parties fall into the host's owned set, and its RETURN re-issues the current scope to both sides of the
/// handoff — the returner's grant and a
/// shrunk refresh to the host (BR-033), so no two suppliers ever hold the same party's reserve. Because the
/// host's supplied-progress reports are throttled, the shrunk refresh carries a FLUSH handshake: the host
/// acks each flagged side with its final local pointers for the dropped parties, and the returner's grant
/// is deferred until those land in the ledger (with host-departure and deadline fallbacks so the returner
/// is never stranded) — see <see cref="HandleControllerReturn"/>.
/// </para>
/// </summary>
internal class BattleHostHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleHostHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IBattleHostRegistry hostRegistry;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IBattleTroopReserveBuilder reserveBuilder;
    private readonly IBattleTroopLedger ledger;
    private readonly IBattleSizeProvider battleSizeProvider;
    private readonly IBattleHostRetentionPolicy retentionPolicy;
    private readonly IBattleHostSuccession succession;
    private readonly IPreferredBattleHosts preferredHosts;
    private readonly IPreferredBattleHostHold preferredHostHold;

    // [Server] Mutable state that lives exactly as long as one battle mission instance. The epoch watermark lives in the
    // succession, because it must survive teardown and increase when the same MapEvent is entered again.
    private readonly Dictionary<string, BattleRuntimeState> battleRuntimeStates = new Dictionary<string, BattleRuntimeState>();
    private long reserveSnapshotRevision;

    private sealed class BattleRuntimeState
    {
        public readonly HashSet<string> AbsentControllers = new HashSet<string>();
        public readonly HashSet<string> PresentControllers = new HashSet<string>();
        public readonly HashSet<string> HostOwnedOfflineControllers = new HashSet<string>();
        // Withdrew from this battle and have not entered it again; their parties stay theirs, never the host's.
        // Folds into one participant status with the sets above in #2181.
        public readonly HashSet<string> WithdrawnControllers = new HashSet<string>();
        public readonly HashSet<string> HostGrantedParties = new HashSet<string>();
        // HostGrantedParties also includes earlier grants for health reports. Only the last grant can shrink.
        public readonly Dictionary<string, BattleSideEnum> HostPartySides = new();
        public readonly List<NetworkBattleReturn> ReturningTroops = new();
        public readonly List<PendingReturn> PendingReturns = new List<PendingReturn>();
        public readonly Dictionary<string, PartyHealthReports> HealthReports = new();
        public readonly List<PendingHealthWithdrawal> HealthWithdrawals = new();
        public readonly Dictionary<string, PendingReturn> DeferredHealthGrants = new();
        public HostEndpoint HostEndpoint;
        // Mission-ready players of a hideout battle waiting for its assault leader to be elected host, in arrival order
        public readonly List<HostEndpoint> HideoutHostCandidates = new List<HostEndpoint>();
        public DateTime HideoutLeaderWaitStartedUtc;
        // Left this battle and have not entered it again, however they left; only the hideout leader wait and the
        // preferred host hold read it, since a graceful hideout leaver is neither withdrawn nor absent
        public readonly HashSet<string> DepartedControllers = new HashSet<string>();
    }

    private sealed class PartyHealthReports
    {
        public NetworkBattleTroopHealth Owner;
        public string OwnerControllerId;
        public NetworkBattleTroopHealth Host;
        public string HostControllerId;
    }

    private sealed class PendingHealthWithdrawal
    {
        public string ControllerId;
        public readonly Dictionary<string, MapEventParty> Parties = new();
        public readonly HashSet<string> AwaitedParties = new();
        public Guid SnapshotId;
        public string HostControllerId;
        public NetPeer HostPeer;
        public int HostEpoch;
        public DateTime RetryUtc;
    }

    private sealed class HostEndpoint
    {
        public string ControllerId;
        public NetPeer Peer;
    }

    /// <summary>
    /// [Server] How long a deferred return grant waits for the host's flush ack (BR-033 handshake) before
    /// the returner is served from the current ledger anyway — the returner must NEVER be stranded on a
    /// lost ack or a legacy host that ignores <c>FlushRequested</c>. Checked on the campaign tick.
    /// Internal-settable so tests can drive the deadline without wall-clock waits.
    /// </summary>
    internal TimeSpan FlushAckDeadline { get; set; } = TimeSpan.FromSeconds(2.5);
    // How long ready players of a hideout battle wait for a connected assault leader that never gets ready, long enough
    // for a slow scene load so the ally does not take the duel again
    internal TimeSpan HideoutLeaderWaitDeadline { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// [Server] How long the first election waits for a higher ranked preferred host that is still loading
    /// before the best ranked ready player is elected anyway. Internal-settable so tests can expire it.
    /// </summary>
    internal TimeSpan PreferredHostWait
    {
        get => preferredHostHold.Wait;
        set => preferredHostHold.Wait = value;
    }

    // [Server] Return grants are deferred behind the shrunk host's flush acks (BR-033 handshake).
    // The ledger only holds the host's last THROTTLED progress report, so the returner must not be served
    // until the host flushed its true local pointers for the parties the shrink refresh dropped. One entry
    // per outstanding returner, completed FIFO as the acks arrive (the refreshes travel one reliable-ordered
    // stream and every flagged side message produces exactly one ack, so ack order matches refresh order),
    // or by the fallbacks: the host's departure serves them, the tick deadline serves them, teardown drops
    // them. Game thread only (all mutation sites run under GameThread.RunSafe or on the campaign tick).
    private sealed class PendingReturn
    {
        public string MapEventId;
        public string ReturnerControllerId;
        public NetPeer ReturnerPeer;
        public string HostControllerId;
        public bool IncludeEmptySides;
        public int AwaitedAcks;
        public DateTime DeadlineUtc;
    }

#if DEBUG
    private readonly object fixtureReadyLock = new object();
    private string fixtureReadyMapEventId;
    private string fixtureExpectedHostId;
    private bool fixtureMissionReady;

    internal bool DeferFixtureMissionReady(string mapEventId, string expectedHostId)
    {
        if (ModInformation.IsServer || string.IsNullOrEmpty(mapEventId) ||
            string.IsNullOrEmpty(expectedHostId) || expectedHostId == controllerIdProvider.ControllerId ||
            hostRegistry.TryGet(mapEventId, out _)) return false;
        lock (fixtureReadyLock)
        {
            if (fixtureReadyMapEventId != null) return false;
            fixtureReadyMapEventId = mapEventId;
            fixtureExpectedHostId = expectedHostId;
            fixtureMissionReady = false;
            return true;
        }
    }

    internal bool CancelFixtureMissionReady(string mapEventId)
    {
        lock (fixtureReadyLock)
        {
            if (fixtureReadyMapEventId == null) return true;
            if (fixtureReadyMapEventId != mapEventId) return false;
            fixtureReadyMapEventId = null;
            fixtureExpectedHostId = null;
            fixtureMissionReady = false;
            return true;
        }
    }

    private bool ShouldDeferFixtureMissionReady(string mapEventId)
    {
        lock (fixtureReadyLock)
        {
            if (fixtureReadyMapEventId != mapEventId) return false;
            // The desired peer may finish loading before this client does.
            if (hostRegistry.TryGet(mapEventId, out var assignment) &&
                assignment.HostControllerId == fixtureExpectedHostId && assignment.Epoch == 1)
            {
                fixtureReadyMapEventId = null;
                fixtureExpectedHostId = null;
                return false;
            }
            fixtureMissionReady = true;
            return true;
        }
    }

    private void ReleaseFixtureMissionReady(NetworkBattleHostAssigned assignment)
    {
        bool release;
        lock (fixtureReadyLock)
        {
            release = fixtureMissionReady && fixtureReadyMapEventId == assignment.MapEventId &&
                fixtureExpectedHostId == assignment.HostControllerId && assignment.Epoch == 1;
            if (!release) return;
            fixtureMissionReady = false;
            fixtureReadyMapEventId = null;
            fixtureExpectedHostId = null;
        }
        network.SendAll(new NetworkRequestBattleHost(assignment.MapEventId, controllerIdProvider.ControllerId));
        Logger.Information("[BattleHost] Released fixture mission-ready request for {MapEventId}", assignment.MapEventId);
    }
#endif

    public BattleHostHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IBattleHostRegistry hostRegistry,
        IControllerIdProvider controllerIdProvider,
        IBattleTroopReserveBuilder reserveBuilder,
        IBattleTroopLedger ledger,
        IBattleSizeProvider battleSizeProvider,
        IBattleHostRetentionPolicy retentionPolicy,
        IBattleHostSuccession succession,
        IPreferredBattleHosts preferredHosts,
        IPreferredBattleHostHold preferredHostHold)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.hostRegistry = hostRegistry;
        this.controllerIdProvider = controllerIdProvider;
        this.reserveBuilder = reserveBuilder;
        this.ledger = ledger;
        this.battleSizeProvider = battleSizeProvider;
        this.retentionPolicy = retentionPolicy;
        this.succession = succession;
        this.preferredHosts = preferredHosts;
        this.preferredHostHold = preferredHostHold;

        messageBroker.Subscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Subscribe<BattleMissionReady>(Handle_BattleMissionReady);
        messageBroker.Subscribe<NetworkRequestBattleHost>(Handle_NetworkRequestBattleHost);
        messageBroker.Subscribe<NetworkBattleHostAssigned>(Handle_NetworkBattleHostAssigned);
        messageBroker.Subscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Subscribe<PlayerDisconnectedFromMapEvent>(Handle_PlayerDisconnectedFromMapEvent);
        messageBroker.Subscribe<NetworkRequestBattleReserves>(Handle_NetworkRequestBattleReserves);
        messageBroker.Subscribe<NetworkBattleSupplyProgress>(Handle_NetworkBattleSupplyProgress);
        messageBroker.Subscribe<NetworkBattleReturn>(Handle_NetworkBattleReturn);
        messageBroker.Subscribe<NetworkBattleTroopHealth>(Handle_NetworkBattleTroopHealth);
        messageBroker.Subscribe<MapEventInvolvedPartiesAdded>(Handle_MapEventInvolvedPartiesAdded);
        messageBroker.Subscribe<BattleResolvedStateRecorded>(Handle_BattleResolvedStateRecorded);
        messageBroker.Subscribe<BattleStateChangeProcessed>(Handle_BattleStateChangeProcessed);
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Subscribe<NetworkRequestRetainedPlayerHero>(Handle_RetainedPlayerHero);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Unsubscribe<BattleMissionReady>(Handle_BattleMissionReady);
        messageBroker.Unsubscribe<NetworkRequestBattleHost>(Handle_NetworkRequestBattleHost);
        messageBroker.Unsubscribe<NetworkBattleHostAssigned>(Handle_NetworkBattleHostAssigned);
        messageBroker.Unsubscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Unsubscribe<PlayerDisconnectedFromMapEvent>(Handle_PlayerDisconnectedFromMapEvent);
        messageBroker.Unsubscribe<NetworkRequestBattleReserves>(Handle_NetworkRequestBattleReserves);
        messageBroker.Unsubscribe<NetworkBattleSupplyProgress>(Handle_NetworkBattleSupplyProgress);
        messageBroker.Unsubscribe<NetworkBattleReturn>(Handle_NetworkBattleReturn);
        messageBroker.Unsubscribe<NetworkBattleTroopHealth>(Handle_NetworkBattleTroopHealth);
        messageBroker.Unsubscribe<MapEventInvolvedPartiesAdded>(Handle_MapEventInvolvedPartiesAdded);
        messageBroker.Unsubscribe<BattleResolvedStateRecorded>(Handle_BattleResolvedStateRecorded);
        messageBroker.Unsubscribe<BattleStateChangeProcessed>(Handle_BattleStateChangeProcessed);
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Unsubscribe<NetworkRequestRetainedPlayerHero>(Handle_RetainedPlayerHero);
    }

    // Forward only the current holder's surrender for a present player and an already-supplied hero.
    private void Handle_RetainedPlayerHero(MessagePayload<NetworkRequestRetainedPlayerHero> payload)
    {
        if (ModInformation.IsClient) return;
        var handoff = payload.What.Handoff;
        var sender = payload.Who as NetPeer;
        GameThread.RunSafe(() =>
        {
            if (sender == null || handoff == null || !handoff.HasValidAuthorityTransition
                || !playerManager.TryGetPlayer(sender, out var holder)
                || holder.ControllerId != handoff.Previous.OwnerControllerId
                || !hostRegistry.TryGet(handoff.BattleInstanceId, out var assignment)
                || assignment.HostControllerId != holder.ControllerId || assignment.Epoch != handoff.HostEpoch
                || !battleRuntimeStates.TryGetValue(handoff.BattleInstanceId, out var state)
                || !state.PresentControllers.Contains(holder.ControllerId)
                || !state.PresentControllers.Contains(handoff.ReturningControllerId)
                || succession.TryGetReportedResult(handoff.BattleInstanceId, out _)
                || !playerManager.TryGetPlayer(handoff.ReturningControllerId, out var player)
                || player.CharacterObjectId != handoff.Previous.CharacterId
                || !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party)
                || !objectManager.TryGetObject<MapEventParty>(handoff.Previous.MapEventPartyId, out var eventParty)
                || eventParty?.Party != party?.Party
                || !ledger.TryGetReserve(handoff.BattleInstanceId, handoff.Previous.MapEventPartyId,
                    out var entries, out int supplied)) return;
            for (int i = 0; i < Math.Min(supplied, entries.Count); i++)
            {
                if (entries[i].CharacterId != handoff.Previous.CharacterId
                    || entries[i].Seed != handoff.Previous.TroopSeed) continue;
                // Entry can precede mission-ready, so the grant needs its host assignment first.
                network.SendAll(succession.ToMessage(handoff.BattleInstanceId, assignment));
                network.SendAll(handoff);
                return;
            }
        }, context: nameof(Handle_RetainedPlayerHero));
    }

    /// <summary>[Client] Entering a battle (still loading): request only the reserves we already OWN, so our
    /// party's troops feed the suppliers during the scene load. No election here — a player on the loading
    /// screen has not yet joined (BR-013); the unowned/NPC sides are decided by the election at mission-ready.</summary>
    private void Handle_PlayerEnteredBattle(MessagePayload<PlayerEnteredBattle> payload)
    {
        if (ModInformation.IsServer) return;

        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId))
            return;

        // On a client, SendAll targets the server (its only connected peer).
        network.SendAll(new NetworkRequestBattleReserves(mapEventId, controllerIdProvider.ControllerId));
        Logger.Information("[BattleHost] Requested own battle reserves at entry for battle {MapEventId}", mapEventId);
    }

    /// <summary>[Client] The battle mission FINISHED LOADING (we are mission-ready, BR-010): ask the server to
    /// elect (or report) the host. The server records these requests in arrival order, so its per-battle
    /// connection order is the mission-ready order (BR-013), except in a hideout, where it follows the hideout state
    /// ready requests.</summary>
    private void Handle_BattleMissionReady(MessagePayload<BattleMissionReady> payload)
    {
        if (ModInformation.IsServer) return;

        var mapEventId = payload.What.MapEventId;
        if (string.IsNullOrEmpty(mapEventId)) return;

#if DEBUG
        if (ShouldDeferFixtureMissionReady(mapEventId)) return;
#endif
        var hideout = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<CoopHideoutMissionLogic>();
        network.SendAll(new NetworkRequestBattleHost(mapEventId, controllerIdProvider.ControllerId,
            hideout?.HasPhaseSnapshot == true));
        Logger.Information("[BattleHost] Mission ready — requested host election for battle {MapEventId}", mapEventId);
    }

    /// <summary>[Server] Elect the host (first MISSION-READY requester wins, or the best ranked preferred host
    /// after a bounded hold, BR-010, or in a hideout the assault leader, with ready allies waiting until it hosts,
    /// leaves or runs out its 90 s, also after a preferred host hold) and add later ready requesters to the successor line in arrival
    /// (= mission-ready) order, preferred ones first by rank (BR-013), except in a hideout, where it follows the
    /// hideout state ready requests; broadcast the assignment.
    /// A duplicate/late requester just gets a re-confirm.</summary>
    private void Handle_NetworkRequestBattleHost(MessagePayload<NetworkRequestBattleHost> payload)
    {
        if (ModInformation.IsClient) return;

        var mapEventId = payload.What.MapEventId;
        var requesterId = payload.What.ControllerId;
        var requester = payload.Who as NetPeer;

        // Reads campaign collections and the shared assignment, so run on the main thread. That also
        // serializes requests for one battle, so concurrent requests cannot double-elect.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent))
                return;

            if (string.IsNullOrEmpty(requesterId) || !IsRequesterInBattle(mapEvent, requesterId))
            {
                Logger.Warning("[BattleHost] Ignoring host request for {MapEventId} from '{Requester}' (not a participant)",
                    mapEventId, requesterId);
                return;
            }

            MarkPresent(mapEventId, requesterId);

            var decision = preferredHostHold.Request(mapEventId, requesterId, requester,
                payload.What.HideoutStateReady, player => IsLoadingPreferredHost(mapEventId, mapEvent, player));
            if (decision == HeldElectionDecision.Release)
                CompleteHeldElection(mapEventId, "no higher ranked preferred host is still loading");
            if (decision != HeldElectionDecision.NotHeld)
                return;

            ProcessHostRequest(mapEventId, mapEvent, requesterId, requester, payload.What.HideoutStateReady);
        });
    }

    // [Server, game thread] Elects or joins the requester and serves its election-time reserves.
    private void ProcessHostRequest(string mapEventId, MapEvent mapEvent, string requesterId, NetPeer requester,
        bool hideoutStateReady)
    {
        // A held election replays several requests, and an earlier one may have finalized the battle.
        if (mapEvent.IsFinalized) return;

        if (hostRegistry.TryGet(mapEventId, out var existing))
        {
            // Host already elected. Record this player in the successor line, preferred hosts first, then join order
            // (idempotent), so migration promotes the first successor still present. A mid-battle joiner lands here too.
            if ((!mapEvent.IsHideoutBattle || hideoutStateReady) &&
                succession.TryAppendSuccessor(mapEventId, requesterId, out var updated))
            {
                Logger.Information("[BattleHost] {Requester} joined battle {MapEventId}; successor line: {Successors}",
                    requesterId, mapEventId, string.Join(", ", updated.SuccessorControllerIds));
            }
            else if (requester != null)
            {
                network.Send(requester, succession.ToMessage(mapEventId, existing));
            }
        }
        else if (ShouldAwaitHideoutLeader(mapEventId, mapEvent, requesterId))
        {
            // The hideout boss duel runs on the host's own hero, so the assault leader must host it
            var runtimeState = GetOrCreateRuntimeState(mapEventId);
            var candidates = runtimeState.HideoutHostCandidates;
            if (candidates.Count == 0)
                runtimeState.HideoutLeaderWaitStartedUtc = DateTime.UtcNow;
            if (!candidates.Any(candidate => candidate.ControllerId == requesterId))
                candidates.Add(new HostEndpoint { ControllerId = requesterId, Peer = requester });
            Logger.Information("[BattleHost] {Requester} is ready for hideout battle {MapEventId}; waiting for its assault leader to host",
                requesterId, mapEventId);
        }
        else if (TryFinalizeEmptyFieldBattle(mapEventId, mapEvent))
        {
            return;
        }
        else
        {
            // A leader's peer clears a frame before its departure runs, so a connected player already waiting still hosts
            // first. A connected leader asking takes over from the waiting players, unless it is still marked absent.
            var waiting = battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState) ? runtimeState.HideoutHostCandidates : null;
            bool anotherPlayerWaits = waiting?.Count > 0 && waiting[0].ControllerId != requesterId;
            bool leaderGone = anotherPlayerWaits && !ShouldAwaitHideoutLeader(mapEventId, mapEvent, controllerId: null);
            bool waiterElected = leaderGone && TryElectFirstHideoutCandidate(mapEventId, mapEvent, runtimeState);
            if (!waiterElected)
                ElectHost(mapEventId, mapEvent, requesterId);
        }

        // A request from a member that had DROPPED is its return: re-scope the reserves (its parties
        // leave the host's scope) before serving, and refresh the shrunk holder. Normally a no-op here —
        // the entry-time reserve request (below) arrives first and already handled the return. When the
        // return's flush handshake is (still) in flight, the grant is deferred: fold this election-time
        // request into the pending grant (upgrading it to carry explicit empties) instead of serving
        // early from a ledger the host has not caught up yet.
        if (DeferHealthGrant(mapEventId, requesterId, requester, includeEmptySides: true)) return;
        bool deferred = HandleControllerReturn(mapEventId, mapEvent, requesterId, requester,
            includeEmptySides: true);
        RememberHostPeer(mapEventId, requesterId, requester);
        if (deferred || TryDeferToPendingReturn(mapEventId, requesterId, requester, includeEmptySides: true))
            return;

        // Feed the ready client the troop reserves it owns — its own parties, plus the unowned (NPC)
        // parties when it is the elected host (BR-010: the NPC grant travels WITH the election). Empties
        // are included here so a side this client owns nothing on is explicitly final and its joint spawn
        // sizing can proceed. Buffered client-side until the supplier exists.
        SendOwnedReserves(mapEventId, mapEvent, requester, requesterId, includeEmptySides: true);
    }

    // A preferred host the held election waits for: in the battle and connected, and not departed, withdrawn or absent,
    // nor already ready and waiting for its hideout assault leader.
    private bool IsLoadingPreferredHost(string mapEventId, MapEvent mapEvent, Player player)
    {
        var controllerId = player.ControllerId;
        if (battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
        {
            bool isGone = runtimeState.DepartedControllers.Contains(controllerId) ||
                runtimeState.WithdrawnControllers.Contains(controllerId) ||
                runtimeState.AbsentControllers.Contains(controllerId) ||
                runtimeState.HideoutHostCandidates.Any(candidate => candidate.ControllerId == controllerId);
            if (isGone) return false;
        }
        return playerManager.IsConnected(player) && IsRequesterInBattle(mapEvent, controllerId);
    }

    // [Server, game thread] A player left or disconnected: forget its held request so a gone player is never
    // elected, and stop waiting if it was the one being waited for.
    private void DropHeldRequest(string mapEventId, MapEvent mapEvent, string controllerId)
    {
        if (mapEvent == null)
        {
            // The map event no longer resolves, so the battle is gone and the whole hold goes with it.
            preferredHostHold.Clear(mapEventId);
            return;
        }

        var decision = preferredHostHold.Drop(mapEventId, controllerId,
            player => IsLoadingPreferredHost(mapEventId, mapEvent, player));
        if (decision == HeldElectionDecision.Release)
            CompleteHeldElection(mapEventId, $"{controllerId} left");
    }

    // [Server, game thread] Elects the best-ranked held requester still in the mission and connected (the first
    // ready one when none is preferred), then replays the rest so they join the successor line.
    private void CompleteHeldElection(string mapEventId, string reason)
    {
        var heldRequests = preferredHostHold.Release(mapEventId);
        if (heldRequests == null) return;
        if (!objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent)) return;
        battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState);

        var requests = heldRequests.Where(held => runtimeState != null &&
            runtimeState.PresentControllers.Contains(held.ControllerId) &&
            playerManager.TryGetPlayer(held.ControllerId, out var player) && playerManager.IsConnected(player) &&
            IsRequesterInBattle(mapEvent, held.ControllerId)).ToList();
        if (requests.Count == 0)
        {
            Logger.Information("[BattleHost] Released the held election for {MapEventId} ({Reason}) with no requester left; nobody elected",
                mapEventId, reason);
            return;
        }

        // OrderBy is stable, so equal ranks keep mission-ready order.
        var host = requests.OrderBy(held => preferredHosts.RankOf(held.ControllerId)).First();
        Logger.Information("[BattleHost] Releasing the held election for {MapEventId} ({Reason}); host {Host}",
            mapEventId, reason, host.ControllerId);

        ProcessHostRequest(mapEventId, mapEvent, host.ControllerId, host.Peer, host.HideoutStateReady);
        foreach (var held in requests)
        {
            if (held != host)
                ProcessHostRequest(mapEventId, mapEvent, held.ControllerId, held.Peer, held.HideoutStateReady);
        }
    }

    /// <summary>[Server] A client asks for the reserves it currently owns: at battle ENTRY (feed its own
    /// parties while it loads), or after taking over a departed owner's troops (a host adopting a leaver, or
    /// a promoted successor) — the reply carries the full owned set at the current ledger pointers so adopted
    /// parties resume cleanly. Empty sides are skipped before the election answers, but a current host receives
    /// both sides so a migration refresh is an explicit, complete snapshot.</summary>
    private void Handle_NetworkRequestBattleReserves(MessagePayload<NetworkRequestBattleReserves> payload)
    {
        if (ModInformation.IsClient) return;

        var mapEventId = payload.What.MapEventId;
        var requesterId = payload.What.ControllerId;
        var requester = payload.Who as NetPeer;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent))
                return;

            if (string.IsNullOrEmpty(requesterId) || !IsRequesterInBattle(mapEvent, requesterId))
            {
                Logger.Warning("[BattleHost] Ignoring reserve request for {MapEventId} from '{Requester}' (not a participant)",
                    mapEventId, requesterId);
                return;
            }

            MarkPresent(mapEventId, requesterId);

            // A request from a member that had DROPPED is its re-entry (BR-033): take its parties back out
            // of the host's reserve scope BEFORE computing the reply — the returner's grant below must carry
            // its own parties again — and push the shrunk holder its refresh. The refresh asks the holder to
            // FLUSH its final local pointers (they can be AHEAD of its throttled reports in the ledger), and
            // while that handshake is in flight the returner's grant is DEFERRED — serving it from the
            // lagging ledger would re-issue descriptors the holder already fielded.
            bool includeEmptySides = hostRegistry.TryGet(mapEventId, out var assignment)
                && assignment.HostControllerId == requesterId;
            if (DeferHealthGrant(mapEventId, requesterId, requester, includeEmptySides)) return;
            bool deferred = HandleControllerReturn(mapEventId, mapEvent, requesterId, requester, includeEmptySides);

            // The current host's adoption/sweep re-request also refreshes its live peer (a promoted host
            // announces itself here after a migration).
            RememberHostPeer(mapEventId, requesterId, requester);

            if (deferred || TryDeferToPendingReturn(mapEventId, requesterId, requester, includeEmptySides))
                return;

            SendOwnedReserves(mapEventId, mapEvent, requester, requesterId, includeEmptySides);
        });
    }

    private void Handle_NetworkBattleTroopHealth(MessagePayload<NetworkBattleTroopHealth> payload)
    {
        if (ModInformation.IsClient || payload.Who is not NetPeer peer) return;
        var message = payload.What;
        if (string.IsNullOrEmpty(message.MapEventId) || string.IsNullOrEmpty(message.PartyId)) return;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetPlayer(peer, out var player) ||
                !playerManager.TryGetPeer(player.ControllerId, out var currentPeer) ||
                !ReferenceEquals(currentPeer, peer) ||
                !battleRuntimeStates.TryGetValue(message.MapEventId, out var state) ||
                !state.PresentControllers.Contains(player.ControllerId)) return;
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(message.MapEventId, out var mapEvent)) return;
            var pending = state.HealthWithdrawals.FirstOrDefault(value => value.SnapshotId == message.SnapshotId);
            bool snapshot = message.SnapshotId != Guid.Empty;
            bool isHost = hostRegistry.TryGet(message.MapEventId, out var assignment)
                && assignment.HostControllerId == player.ControllerId;
            MapEventParty party;
            if (snapshot)
            {
                if (pending == null || !isHost || pending.HostEpoch != assignment.Epoch
                    || !ReferenceEquals(pending.HostPeer, peer)
                    || !pending.AwaitedParties.Contains(message.PartyId)
                    || !pending.Parties.TryGetValue(message.PartyId, out party)) return;
            }
            else
            {
                if (!objectManager.TryGetObjectWithLogging<MapEventParty>(message.PartyId, out party)
                    || party.Party?.MapEventSide?.MapEvent != mapEvent
                    || !IsRequesterInBattle(mapEvent, player.ControllerId)) return;
                bool ownsRetainedAgents = isHost && state.HostGrantedParties.Contains(message.PartyId);
                if (!ownsRetainedAgents && !BuildOwnedReserves(message.MapEventId, mapEvent,
                    player.ControllerId, includeEmptySides: false)
                    .Exists(side => Array.Exists(side.Parties, reserve => reserve.PartyId == message.PartyId))) return;
            }

            if (!state.HealthReports.TryGetValue(message.PartyId, out var reports))
                state.HealthReports[message.PartyId] = reports = new PartyHealthReports();
            if (isHost)
            {
                reports.Host = message;
                reports.HostControllerId = player.ControllerId;
                if (reports.OwnerControllerId == player.ControllerId) reports.Owner = null;
            }
            else
            {
                reports.Owner = message;
                reports.OwnerControllerId = player.ControllerId;
            }
            ApplyPartyHealth(mapEvent, party, reports);
            if (snapshot && pending.AwaitedParties.Remove(message.PartyId) && pending.AwaitedParties.Count == 0)
                CompleteHealthWithdrawal(message.MapEventId, mapEvent, state, pending);
        }, context: nameof(Handle_NetworkBattleTroopHealth));
    }

    private void ApplyPartyHealth(MapEvent mapEvent, MapEventParty party, PartyHealthReports reports)
    {
        var survivors = new Dictionary<int, float>();
        var routed = new Dictionary<int, float>();
        int supplied = 0;
        foreach (var report in new[] { reports.Host, reports.Owner })
        {
            if (report == null) continue;
            supplied = Math.Max(supplied, report.SuppliedCount);
            if (report.Survivors != null)
                foreach (var value in report.Survivors) survivors[value.Key] = value.Value;
            if (report.RoutedSurvivors != null)
                foreach (var value in report.RoutedSurvivors) routed[value.Key] = value.Value;
        }
        reserveBuilder.RecordHealth(mapEvent, party, survivors, supplied, routed);
    }

    private bool DeferHealthGrant(string mapEventId, string controllerId, NetPeer peer, bool includeEmptySides)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var state) || state.HealthWithdrawals.Count == 0)
            return false;
        if (!state.DeferredHealthGrants.TryGetValue(controllerId, out var grant))
            state.DeferredHealthGrants[controllerId] = grant = new PendingReturn
            {
                MapEventId = mapEventId, ReturnerControllerId = controllerId,
            };
        grant.ReturnerPeer = peer;
        grant.IncludeEmptySides |= includeEmptySides;
        return true;
    }

    // Forgets a departing controller's party reserves once its last troop health is in, and keeps it out of the host's scope.
    private void WithdrawPartyReserves(string mapEventId, MapEvent mapEvent, string controllerId)
    {
        if (mapEvent.IsHideoutBattle) return;
        var state = GetOrCreateRuntimeState(mapEventId);
        if (!state.WithdrawnControllers.Add(controllerId)) return;
        if (state.HealthWithdrawals.Any(value => value.ControllerId == controllerId)) return;
        var pending = new PendingHealthWithdrawal { ControllerId = controllerId };
        foreach (var party in mapEvent.AttackerSide.Parties.Concat(mapEvent.DefenderSide.Parties))
        {
            if (party.Party?.MobileParty == null
                || !objectManager.TryGetId(party.Party.MobileParty, out var mobilePartyId)
                || !playerManager.Players.Any(player => player.ControllerId == controllerId && player.MobilePartyId == mobilePartyId)
                || !objectManager.TryGetId(party, out var partyId)) continue;
            pending.Parties.Add(partyId, party);
            if (state.HostGrantedParties.Contains(partyId)) pending.AwaitedParties.Add(partyId);
        }
        state.HealthWithdrawals.Add(pending);
        if (pending.AwaitedParties.Count == 0 || !hostRegistry.TryGet(mapEventId, out var assignment)
            || assignment.HostControllerId == controllerId)
            CompleteHealthWithdrawal(mapEventId, mapEvent, state, pending);
        else
            RequestWithdrawalHealth(mapEventId, mapEvent, state, pending);
    }

    private void RequestWithdrawalHealth(string mapEventId, MapEvent mapEvent, BattleRuntimeState state,
        PendingHealthWithdrawal pending)
    {
        // No host, or a kept host that left and never answers again: the health already reported is all there is.
        if (!hostRegistry.TryGet(mapEventId, out var assignment) || assignment.KeptAfterResult)
        {
            CompleteHealthWithdrawal(mapEventId, mapEvent, state, pending);
            return;
        }
        pending.RetryUtc = DateTime.UtcNow + FlushAckDeadline;
        if (!state.PresentControllers.Contains(assignment.HostControllerId)
            || !playerManager.TryGetPeer(assignment.HostControllerId, out var peer)) return;
        if (pending.HostEpoch != assignment.Epoch || !ReferenceEquals(pending.HostPeer, peer))
        {
            pending.SnapshotId = Guid.NewGuid();
            pending.HostControllerId = assignment.HostControllerId;
            pending.HostPeer = peer;
            pending.HostEpoch = assignment.Epoch;
        }
        network.Send(peer, new NetworkRequestBattleTroopHealth(mapEventId,
            pending.AwaitedParties.ToArray(), pending.SnapshotId));
    }

    private void CompleteHealthWithdrawal(string mapEventId, MapEvent mapEvent, BattleRuntimeState state,
        PendingHealthWithdrawal pending)
    {
        state.HealthWithdrawals.Remove(pending);
        network.SendAll(new NetworkBattleTroopHealthCollected(mapEventId, pending.Parties.Keys.ToArray()));
        foreach (var party in pending.Parties)
        {
            reserveBuilder.ForgetParty(mapEvent, party.Value);
            state.HealthReports.Remove(party.Key);
            state.HostGrantedParties.Remove(party.Key);
        }
        if (state.HealthWithdrawals.Count != 0) return;
        var grants = state.DeferredHealthGrants.Values.ToArray();
        state.DeferredHealthGrants.Clear();
        foreach (var grant in grants)
        {
            if (!state.PresentControllers.Contains(grant.ReturnerControllerId)
                || !playerManager.TryGetPeer(grant.ReturnerControllerId, out var peer)
                || !ReferenceEquals(peer, grant.ReturnerPeer)) continue;
            RememberHostPeer(mapEventId, grant.ReturnerControllerId, peer);
            if (!HandleControllerReturn(mapEventId, mapEvent, grant.ReturnerControllerId,
                peer, grant.IncludeEmptySides)
                && !TryDeferToPendingReturn(mapEventId, grant.ReturnerControllerId, peer, grant.IncludeEmptySides))
                SendOwnedReserves(mapEventId, mapEvent, peer, grant.ReturnerControllerId, grant.IncludeEmptySides);
        }
    }

    private void Handle_BattleResolvedStateRecorded(MessagePayload<BattleResolvedStateRecorded> payload)
    {
        if (ModInformation.IsClient)
            return;

        succession.RecordReportedResult(payload.What.MapEventId, payload.What.BattleState);
    }

    // [Server, game thread] The map event committed the battle's result, so its host no longer owns anything to hand on.
    private void Handle_BattleStateChangeProcessed(MessagePayload<BattleStateChangeProcessed> payload)
    {
        if (ModInformation.IsClient)
            return;

        var processed = payload.What;
        if (!processed.Applied || !BattleResultCommitter.IsSupportedResultState(processed.BattleState))
            return;

        if (battleRuntimeStates.ContainsKey(processed.MapEventId))
            succession.MarkConcluded(processed.MapEventId);
    }

    /// <summary>[Server] Send the requester every reserve it owns, one message per side. With
    /// <paramref name="includeEmptySides"/> a side the requester owns nothing on is sent as an explicit empty
    /// (election/migration replies — finalizes the side so sizing proceeds); without it, empty sides are
    /// skipped (entry replies — the unowned sides are not decided until the election).</summary>
    private void SendOwnedReserves(string mapEventId, MapEvent mapEvent, NetPeer requester, string requesterId, bool includeEmptySides)
    {
        if (requester == null || DeferHealthGrant(mapEventId, requesterId, requester, includeEmptySides)) return;
        SendSideReserves(requester, mapEventId, BuildOwnedReserves(mapEventId, mapEvent, requesterId, includeEmptySides));
    }

    // [Server, game thread] The per-side reserve messages a requester's grant/refresh consists of, at the
    // current ledger pointers. Split from the send so the BR-033 shrink refresh knows how many flush acks
    // to await BEFORE any flagged message goes out.
    private List<SideReserve> BuildOwnedReserves(string mapEventId, MapEvent mapEvent, string requesterId,
        bool includeEmptySides)
    {
        bool isHost = hostRegistry.TryGet(mapEventId, out var assignment)
            && assignment.HostControllerId == requesterId;

        // The parties of DROPPED members fall into the host's scope until they return (reserve half of the
        // BR-031 adoption); the builder treats their owners as absent.
        battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState);
        var absent = runtimeState?.AbsentControllers;

        var present = runtimeState != null
            ? new HashSet<string>(runtimeState.PresentControllers)
            : new HashSet<string>();
        // A controller that withdrew keeps its party while it is away, so an offline one never falls to the host.
        if (runtimeState != null)
            present.UnionWith(runtimeState.WithdrawnControllers);
        foreach (var player in playerManager.Players)
            if (playerManager.IsConnected(player))
                present.Add(player.ControllerId);
        present.Add(requesterId);
        if (assignment != null)
        {
            present.Add(assignment.HostControllerId);
            foreach (var successor in assignment.SuccessorControllerIds)
                present.Add(successor);
        }
        if (isHost)
            TrackOfflineControllersInHostScope(mapEventId, mapEvent, present);

        var sides = new List<SideReserve>();
        foreach (var sideReserve in reserveBuilder.GetOwnedReserves(mapEvent, requesterId, isHost, absent, present))
        {
            if (!includeEmptySides && (sideReserve.Parties == null || sideReserve.Parties.Length == 0))
                continue;
            if (isHost)
                foreach (var party in sideReserve.Parties)
                    GetOrCreateRuntimeState(mapEventId).HostGrantedParties.Add(party.PartyId);
            sides.Add(sideReserve);
        }
        return sides;
    }

    private void SendSideReserves(NetPeer receiver, string mapEventId, List<SideReserve> reserves, PendingReturn pending = null)
    {
        if (receiver == null) return;
        if (battleRuntimeStates.TryGetValue(mapEventId, out var state) && ReferenceEquals(state.HostEndpoint?.Peer, receiver))
        {
            state.HostPartySides.Clear();
            foreach (var side in reserves)
                foreach (var party in side.Parties)
                    state.HostPartySides[party.PartyId] = side.Side;
        }

        long allocationRevision = ++reserveSnapshotRevision;
        int battleSize = battleSizeProvider.GetBattleSize();
        foreach (var sideReserve in reserves)
            network.Send(receiver, new NetworkBattleTroopReserve(
                mapEventId, (int)sideReserve.Side, sideReserve.Parties, sideReserve.TotalTroops,
                sideReserve.PlayerOwnedPartyCount, allocationRevision, battleSize, flushRequested: pending != null,
                returnerControllerId: pending?.ReturnerControllerId));
    }

    // [Server, game thread] A late party changes the complete side totals and, when it is AI-owned, expands
    // the current host's reserve. Refresh every participating peer so owner shares stay proportional.
    private void Handle_MapEventInvolvedPartiesAdded(MessagePayload<MapEventInvolvedPartiesAdded> payload)
    {
        if (ModInformation.IsClient) return;
        var mapEvent = payload.What.MapEvent;
        if (mapEvent == null || !objectManager.TryGetId(mapEvent, out var mapEventId)) return;
        GameThread.RunSafe(() => RefreshReservesAfterPartiesAdded(mapEventId, mapEvent));
    }

    private void RefreshReservesAfterPartiesAdded(string mapEventId, MapEvent mapEvent)
    {
        if (!hostRegistry.TryGet(mapEventId, out var assignment)) return;
        foreach (var player in playerManager.Players)
        {
            if (!playerManager.IsConnected(player) || !IsRequesterInBattle(mapEvent, player.ControllerId))
                continue;
            if (!playerManager.TryGetPeer(player.ControllerId, out var peer))
                continue;

            if (player.ControllerId == assignment.HostControllerId)
                network.Send(peer, new NetworkBattleReserveOwnershipExpanded(mapEventId));

            SendOwnedReserves(mapEventId, mapEvent, peer, player.ControllerId, includeEmptySides: true);
        }
    }

    /// <summary>[Server, game thread] Record the current host's live peer for this battle, from one of its
    /// own requests. A non-host requester leaves the record untouched.</summary>
    private void RememberHostPeer(string mapEventId, string requesterId, NetPeer requester)
    {
        if (requester == null) return;
        if (!hostRegistry.TryGet(mapEventId, out var assignment) || assignment.HostControllerId != requesterId)
            return;

        GetOrCreateRuntimeState(mapEventId).HostEndpoint = new HostEndpoint
        {
            ControllerId = requesterId,
            Peer = requester,
        };
    }

    /// <summary>
    /// [Server, game thread] The requester became present in a battle: its parties leave the host's reserve
    /// scope (BR-033). This also covers a player who was offline before mission membership, whose party the
    /// host may already hold. Because nothing else tells the holder to let go, the current host is
    /// RE-FED its owned set — now without the returned parties, with explicit empties so a side that became
    /// empty is cleared — using the same NetworkBattleTroopReserve REPLACE semantics migration re-feeds use.
    /// The refresh is sent with <c>FlushRequested</c>: the ledger only holds the host's last THROTTLED
    /// progress report and can lag its true local pointer, so the returner's grant is DEFERRED (a pending
    /// return is recorded; returns true) until the host's flush acks land the dropped parties' final
    /// pointers in the ledger — otherwise descriptors the host fielded in the report gap would be re-served
    /// and spawn twice. Fallbacks guarantee the returner is never stranded: no live host peer serves it
    /// immediately from the ledger (return false — the pre-handshake race accepted), the host's departure
    /// serves outstanding pendings, and the campaign-tick deadline serves them when no ack ever arrives.
    /// Ordering guarantees: all scope decisions (drop-marking, this return, both replies) serialize on the
    /// server game thread against one ledger snapshot; server→host messages are reliable-ordered on the
    /// host's stream, so this refresh can never be overtaken by an earlier, fatter grant; and pointers can
    /// never rewind — the refresh carries the ledger's monotonic pointers and the supplier resumes from
    /// max(local, server). A duplicate request changes nothing.
    /// </summary>
    /// <returns>True when the requester's grant is handled through a pending return (deferred behind the
    /// host's flush acks — possibly already completed inline) so the caller must not also serve it.</returns>
    private bool HandleControllerReturn(string mapEventId, MapEvent mapEvent, string requesterId,
        NetPeer requesterPeer, bool includeEmptySides)
    {
        if (string.IsNullOrEmpty(requesterId)) return false;
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState)) return false;

        bool returnedFromAbsence = runtimeState.AbsentControllers.Remove(requesterId);
        bool reclaimedOfflineParty = runtimeState.HostOwnedOfflineControllers.Remove(requesterId);
        if (!returnedFromAbsence && !reclaimedOfflineParty) return false;

        Logger.Information("[BattleHost] {Controller} became present in battle {MapEventId}; its parties leave the host's reserve scope",
            requesterId, mapEventId);

        if (!hostRegistry.TryGet(mapEventId, out var assignment))
            return false;
        if (assignment.HostControllerId == requesterId)
            return false; // the returner IS the current host — the grant it is about to receive is the refresh

        var host = runtimeState.HostEndpoint;
        if (host == null || host.ControllerId != assignment.HostControllerId)
        {
            // A promoted host that has not re-requested yet has no live peer recorded — and needs no refresh:
            // its own upcoming adoption re-request is already served the post-return scope. With no holder to
            // flush, the caller serves the returner straight from the ledger (fallback: never strand it).
            Logger.Information("[BattleHost] No live peer recorded for host {Host} of {MapEventId}; skipping reserve refresh (its next request is already re-scoped)",
                assignment.HostControllerId, mapEventId);
            return false;
        }

        // Build the shrunk refresh BEFORE recording the pending so the awaited ack count (one per side
        // message) is known, and record the pending BEFORE sending so an ack can never miss it — the sends
        // can complete the whole handshake inline (the in-process test harness delivers synchronously).
        var refresh = BuildOwnedReserves(mapEventId, mapEvent, host.ControllerId, includeEmptySides: true);
        if (refresh.Count == 0 || requesterPeer == null)
        {
            // Nothing to flush, or no peer to defer a grant for: refresh unflagged (legacy semantics) and
            // let the caller serve immediately from the ledger.
            SendSideReserves(host.Peer, mapEventId, refresh);
            Logger.Information("[BattleHost] Refreshed host {Host}'s reserve scope for {MapEventId} after {Controller} returned",
                host.ControllerId, mapEventId, requesterId);
            return false;
        }

        var pending = new PendingReturn
        {
            MapEventId = mapEventId,
            ReturnerControllerId = requesterId,
            ReturnerPeer = requesterPeer,
            HostControllerId = host.ControllerId,
            IncludeEmptySides = includeEmptySides,
            AwaitedAcks = refresh.Count,
            DeadlineUtc = DateTime.UtcNow + FlushAckDeadline,
        };
        runtimeState.PendingReturns.Add(pending);

        // Queue the wait ahead of both the shrink and any promotion, even if the host never acks.
        if (mapEvent.IsFieldBattle)
        {
            var deadline = CoopTroopSupplier.ReturnDeadlineUtc();
            var retained = new HashSet<string>(refresh.SelectMany(side => side.Parties).Select(party => party.PartyId));
            var dropped = runtimeState.HostPartySides.Where(party => !retained.Contains(party.Key));
            foreach (var side in dropped.GroupBy(party => party.Value))
                SendReturningTroops(runtimeState, mapEventId, requesterId, side.Key, deadline.Ticks,
                    side.Select(party => party.Key));
        }
        SendSideReserves(host.Peer, mapEventId, refresh, pending);
        Logger.Information("[BattleHost] Refreshed host {Host}'s reserve scope for {MapEventId} after {Controller} returned; the return grant awaits {Acks} flush ack(s)",
            host.ControllerId, mapEventId, requesterId, refresh.Count);
        return true;
    }

    /// <summary>[Server, game thread] A repeat request from a controller whose return grant is still
    /// PENDING — e.g. the mission-ready election request arriving while the entry request's flush handshake
    /// is in flight: fold it into the pending grant instead of serving early from the not-yet-caught-up
    /// ledger. The eventual grant is upgraded to explicit empties when any folded request needed them (the
    /// election reply's sizing contract), and the peer is refreshed. Duplicate returns are thereby
    /// idempotent: one grant serves them all once the acks (or a fallback) land.</summary>
    private bool TryDeferToPendingReturn(string mapEventId, string requesterId, NetPeer requesterPeer, bool includeEmptySides)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            return false;

        foreach (var pending in runtimeState.PendingReturns)
        {
            if (pending.ReturnerControllerId != requesterId)
                continue;

            pending.IncludeEmptySides |= includeEmptySides;
            if (requesterPeer != null)
                pending.ReturnerPeer = requesterPeer;
            Logger.Information("[BattleHost] Folded {Controller}'s reserve request for {MapEventId} into its pending return (grant deferred until the host's flush ack)",
                requesterId, mapEventId);
            return true;
        }
        return false;
    }

    /// <summary>[Server] A FLUSH ACK from the shrunk holder (BR-033 handshake): land the flushed pointers in
    /// the LEDGER first, then complete the battle's oldest pending return once all of its refresh messages
    /// are acked — the returner's grant is then computed at the caught-up pointers. The pointers are applied
    /// to the injected ledger directly rather than relying on <c>BattleSupplyProgressHandler</c> having run
    /// first: broker delivery order between two subscribers is registration-order dependent with no
    /// contract, while the direct apply makes ack-before-grant self-contained — and the double application
    /// is harmless because <c>ReportSupplied</c> is monotonic and clamped. Acks complete pendings FIFO per
    /// battle: the refreshes travel the host's one reliable-ordered stream and every flagged side message
    /// produces exactly one ack, so ack arrival order matches refresh order. A stale or duplicate ack (its
    /// pending already completed by a fallback, or none ever existed) still lands its pointers and changes
    /// nothing else. Periodic (non-flush) reports stay <c>BattleSupplyProgressHandler</c>'s job.</summary>
    private void Handle_NetworkBattleSupplyProgress(MessagePayload<NetworkBattleSupplyProgress> payload)
    {
        if (ModInformation.IsClient) return;

        var message = payload.What;
        if (!message.IsFlush) return;

        // Pending-return state is game-thread-only (as is serving the grant).
        GameThread.RunSafe(() =>
        {
            if (message.Entries != null)
                foreach (var entry in message.Entries)
                    ledger.ReportSupplied(message.MapEventId, entry.PartyId, entry.SuppliedCount);

            if (!battleRuntimeStates.TryGetValue(message.MapEventId, out var runtimeState)
                || runtimeState.PendingReturns.Count == 0)
                return;

            var pendings = runtimeState.PendingReturns;
            var pending = pendings[0];
            if (--pending.AwaitedAcks > 0)
                return;

            pendings.RemoveAt(0);

            ServePendingReturn(pending, "the host's flush acks caught the ledger up");
        });
    }

    /// <summary>[Server, game thread — published by the Campaign.Tick postfix] Deadline sweep for pending
    /// returns: a flush ack that never arrives (a legacy host without the handshake, a lost message) must
    /// not strand the returner — past <see cref="FlushAckDeadline"/> it is served from the current ledger
    /// with a warning, accepting the pre-handshake race for that one grant. Tick-driven on purpose: no
    /// background timers into the broker/network.</summary>
    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload)
    {
        if (ModInformation.IsClient) return;
        if (battleRuntimeStates.Count == 0 && !preferredHostHold.HasHeldElections) return;

        var now = DateTime.UtcNow;
        if (preferredHostHold.HasHeldElections)
            foreach (var held in preferredHostHold.ExpiredBattles(now))
                CompleteHeldElection(held, "the preferred host wait expired");

        if (battleRuntimeStates.Count == 0) return;

        foreach (var battle in battleRuntimeStates.ToArray())
        {
            if (battle.Value.HideoutHostCandidates.Count == 0 || now < battle.Value.HideoutLeaderWaitStartedUtc + HideoutLeaderWaitDeadline ||
                hostRegistry.TryGet(battle.Key, out _) || !objectManager.TryGetObject<MapEvent>(battle.Key, out var waitingEvent))
                continue;

            if (TryElectFirstHideoutCandidate(battle.Key, waitingEvent, battle.Value))
                Logger.Warning("[BattleHost] Assault leader of hideout battle {MapEventId} was not ready within {Deadline}; elected the earliest connected ready player",
                    battle.Key, HideoutLeaderWaitDeadline);
        }
        foreach (var battle in battleRuntimeStates.ToArray())
            foreach (var withdrawal in battle.Value.HealthWithdrawals.ToArray())
                if (now >= withdrawal.RetryUtc && objectManager.TryGetObject<MapEvent>(battle.Key, out var mapEvent))
                    RequestWithdrawalHealth(battle.Key, mapEvent, battle.Value, withdrawal);
        List<PendingReturn> expired = null;
        foreach (var runtimeState in battleRuntimeStates.Values)
            foreach (var pending in runtimeState.PendingReturns)
                if (now >= pending.DeadlineUtc)
                    (expired ??= new List<PendingReturn>()).Add(pending);
        if (expired == null) return;

        foreach (var pending in expired)
        {
            if (battleRuntimeStates.TryGetValue(pending.MapEventId, out var runtimeState))
                runtimeState.PendingReturns.Remove(pending);

            Logger.Warning("[BattleHost] Host {Host} never acked the reserve flush for {MapEventId} within {Deadline}; serving {Controller}'s return grant from the current ledger",
                pending.HostControllerId, pending.MapEventId, FlushAckDeadline, pending.ReturnerControllerId);
            ServePendingReturn(pending, "flush-ack deadline");
        }
    }

    // [Server, game thread] Complete a pending return: serve the returner its owned reserves at the
    // ledger's current pointers (isHost/absent are evaluated at serve time, so a returner promoted while it
    // waited is served its post-promotion scope). The reason makes the completing path visible in the logs.
    private void ServePendingReturn(PendingReturn pending, string reason)
    {
        if (!objectManager.TryGetObject<MapEvent>(pending.MapEventId, out var mapEvent))
        {
            Logger.Warning("[BattleHost] Dropping the pending return grant of {Controller} to {MapEventId}: the map event no longer resolves",
                pending.ReturnerControllerId, pending.MapEventId);
            return;
        }

        // The host can have fielded more than its last periodic report. Trim those seeds before the grant.
        if (battleRuntimeStates.TryGetValue(pending.MapEventId, out var state))
            foreach (var wait in state.ReturningTroops.Where(w => w.ControllerId == pending.ReturnerControllerId).ToArray())
                SendReturningTroops(state, wait.MapEventId, wait.ControllerId, wait.Side, wait.DeadlineUtcTicks,
                    wait.Parties.Select(party => party.PartyId));

        SendOwnedReserves(pending.MapEventId, mapEvent, pending.ReturnerPeer, pending.ReturnerControllerId, pending.IncludeEmptySides);
        Logger.Information("[BattleHost] Served {Controller}'s deferred return grant for {MapEventId} ({Reason})",
            pending.ReturnerControllerId, pending.MapEventId, reason);
    }

    // [Server, game thread] The host owing flush acks DEPARTED: no ack is coming — serve every pending
    // return that was waiting on it from the CURRENT ledger (whatever the departed host fielded past its
    // last throttled report is lost with it; the pre-handshake race is accepted over stranding a returner).
    private void ServePendingReturnsAwaitingHost(string mapEventId, string departedHostId)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            return;

        var pendings = runtimeState.PendingReturns;
        var toServe = new List<PendingReturn>();
        for (int i = pendings.Count - 1; i >= 0; i--)
        {
            if (pendings[i].HostControllerId != departedHostId)
                continue;
            toServe.Insert(0, pendings[i]);
            pendings.RemoveAt(i);
        }
        foreach (var pending in toServe)
            ServePendingReturn(pending, "the host departed before its flush ack");
    }

    // [Server, game thread] A host left that nobody takes over from: every withdrawal waits on it, and it never answers, so
    // each completes from the health already reported.
    private void CompleteWithdrawalsOfDepartedHost(string mapEventId, MapEvent mapEvent)
    {
        if (mapEvent == null || !battleRuntimeStates.TryGetValue(mapEventId, out var state)) return;

        foreach (var withdrawal in state.HealthWithdrawals.ToArray())
            CompleteHealthWithdrawal(mapEventId, mapEvent, state, withdrawal);
    }

    // [Server, game thread] The RETURNER dropped again while its grant was still pending: cancel it — there
    // is no one to serve, and its next return restarts the handshake against the then-current scope.
    private void CancelPendingReturns(string mapEventId, string returnerControllerId)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            return;

        var pendings = runtimeState.PendingReturns;
        for (int i = pendings.Count - 1; i >= 0; i--)
        {
            if (pendings[i].ReturnerControllerId != returnerControllerId)
                continue;
            pendings.RemoveAt(i);
            Logger.Information("[BattleHost] Cancelled the pending return grant of {Controller} to {MapEventId}: it departed again before the flush ack",
                returnerControllerId, mapEventId);
        }
    }

    /// <summary>[Server] A member departed a battle: promote the next successor if it was the host (host
    /// migration), or drop it from the successor line otherwise; broadcast the updated assignment.</summary>
    private void Handle_MissionMemberDeparted(MessagePayload<MissionMemberDeparted> payload)
    {
        if (ModInformation.IsClient) return;

        var controllerId = payload.What.ControllerId;
        var mapEventId = payload.What.InstanceId;

        // Release before a later battle-start request can be handled on this poll thread. The reliable ordered
        // stream guarantees the departure is published first, but the host/reserve cleanup below runs next frame.
        if (payload.What.IsInstanceEmpty && ServerBattleModeArbiter.ReleaseMission(mapEventId))
            network.SendAll(new NetworkBattleModeSet(mapEventId, (int)BattleStartMode.Unclaimed));

        // Mutates the shared assignment, so run on the main thread (serializes with election).
        GameThread.RunSafe(() =>
        {
            MarkDeparted(mapEventId, controllerId);

            // BR-017: the server-observed empty instance, not who left last, destroys the instance record, so a
            // successor emptying it after the host's unobserved departure leaves no stale assignment behind. BR-017
            // covers the map event and the reopened modes. Idempotent: a duplicate empty departure finds nothing.
            if (payload.What.IsInstanceEmpty)
            {
                if (hostRegistry.TryGet(mapEventId, out _))
                {
                    Logger.Information("[BattleHost] Battle {MapEventId} instance is empty after {Controller} departed; clearing host assignment",
                        mapEventId, controllerId);
                    hostRegistry.Remove(mapEventId);
                }

                // Forget the WHOLE map event's reserves — not just the leaver's own party — so restarting the
                // SAME map event re-flattens every party (the AI/enemy parties the host had been fielding
                // included). Otherwise their supplied pointers stay at the end and only the re-flattened
                // rejoiner's party re-spawns.
                if (objectManager.TryGetObject<MapEvent>(mapEventId, out var abandonedEvent))
                {
                    if (TryFinalizeAbandonedHideout(mapEventId, abandonedEvent)) return;
                    reserveBuilder.ForgetMapEvent(abandonedEvent, preserveHealth: true);
                }

                // Battle over as far as this instance is concerned — drop its scope bookkeeping with it.
                ClearBattleRecords(mapEventId);
                return;
            }

            // Departure bookkeeping runs BEFORE the host-assignment check: a member can leave while every
            // participant is still on the loading screen, so no host has been elected yet. A withdrawal
            // forgets the player's reserve party, so a rejoin re-flattens and re-spawns it fresh. An explicit
            // non-withdrawing absence keeps the reserve and marks the member ABSENT so its parties resolve into
            // the reserve scope of whoever fields them next. Gating this on
            // an existing host assignment orphaned a member that dropped BEFORE any election: the eventual
            // first-ready host's reserve build never saw the drop, so it never inherited that still-registered
            // party.
            // At sea a disconnect withdraws too: the player's hulls leave with it and a return is a late join (D4).
            objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent);
            bool newlyAbsent = false;
            if (payload.What.Withdraws)
            {
                if (mapEvent != null)
                    WithdrawPartyReserves(mapEventId, mapEvent, controllerId);
            }
            else
            {
                newlyAbsent = MarkAbsent(mapEventId, controllerId);
            }

            // If the departed member had a return grant pending (it re-entered and dropped AGAIN before the
            // host's flush ack), the grant is moot — cancel it rather than serve a gone peer.
            CancelPendingReturns(mapEventId, controllerId);
            if (battleRuntimeStates.TryGetValue(mapEventId, out var departedState))
                foreach (var report in departedState.HealthReports)
                    if (report.Value.OwnerControllerId == controllerId
                        && !departedState.HealthWithdrawals.Any(value => value.Parties.ContainsKey(report.Key)))
                        report.Value.Owner = null;

            if (!hostRegistry.TryGet(mapEventId, out var assignment))
            {
                // No host elected yet. A held election released here runs after the bookkeeping above, so a
                // dropped leaver's parties are already in its host's grant.
                ElectAwaitingHideoutHost(mapEventId, mapEvent, controllerId);
                DropHeldRequest(mapEventId, mapEvent, controllerId);
                return;
            }

            if (FinishHostDeparture(mapEventId, mapEvent, controllerId)) return;

            if (mapEvent != null && battleRuntimeStates.TryGetValue(mapEventId, out var healthState))
                foreach (var withdrawal in healthState.HealthWithdrawals.ToArray())
                    if (withdrawal.HostControllerId == controllerId)
                    {
                        // A graceful holder already sent its final snapshots before its departure.
                        if (payload.What.WasRetreat && withdrawal.AwaitedParties.All(partyId =>
                            healthState.HealthReports.TryGetValue(partyId, out var reports)
                            && reports.HostControllerId == controllerId && reports.Host != null))
                            CompleteHealthWithdrawal(mapEventId, mapEvent, healthState, withdrawal);
                        else
                            RequestWithdrawalHealth(mapEventId, mapEvent, healthState, withdrawal);
                    }

            if (newlyAbsent && mapEvent != null && assignment.HostControllerId != controllerId)
                RefreshHostAfterMemberDrop(mapEventId, mapEvent, assignment.HostControllerId, controllerId);
        });
    }

    // [Server, game thread] Moves the battle's hosting past a departure and finishes what a departed host owed; true when
    // nothing else of the departure applies (the host is kept, or the battle has no host left).
    private bool FinishHostDeparture(string mapEventId, MapEvent mapEvent, string controllerId)
    {
        // The departed host's recorded peer is stale. Cleared first: a promoted host's re-request can record its own
        // peer while the promotion is still being sent (the in-process harness delivers synchronously).
        if (battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState)
            && runtimeState.HostEndpoint?.ControllerId == controllerId)
            runtimeState.HostEndpoint = null;

        switch (succession.MemberDeparted(mapEventId, controllerId))
        {
            case HostDepartureOutcome.Kept:
                // Nobody takes over what the kept host still owed, so its withdrawals and pending returns finish now.
                CompleteWithdrawalsOfDepartedHost(mapEventId, mapEvent);
                ServePendingReturnsAwaitingHost(mapEventId, controllerId);
                return true;
            case HostDepartureOutcome.Hostless:
                FinishHostlessDeparture(mapEventId, mapEvent, controllerId);
                return true;
            case HostDepartureOutcome.Promoted:
                // AFTER the promotion, so a grant pending on the departed host is scoped against the new assignment.
                ServePendingReturnsAwaitingHost(mapEventId, controllerId);
                return false;
            default:
                return false;
        }
    }

    // [Server, game thread] The host left with no mission-ready successor while a participant is still loading. The
    // reserves re-flatten so the eventual host re-spawns the whole roster, but the departed host stays ABSENT so its party
    // falls to that host's scope; the full teardown that clears absent markers runs only on an empty instance.
    private void FinishHostlessDeparture(string mapEventId, MapEvent mapEvent, string controllerId)
    {
        if (TryFinalizeAbandonedHideout(mapEventId, mapEvent)) return;

        Logger.Warning("[BattleHost] Host {Host} left battle {MapEventId} with no ready successors (players still loading); re-flattening reserves but keeping the departed host absent so the eventual host inherits its party",
            controllerId, mapEventId);
        if (objectManager.TryGetObject<MapEvent>(mapEventId, out var abandonedEvent))
        {
            reserveBuilder.ForgetMapEvent(abandonedEvent, preserveHealth: true);
            CompleteWithdrawalsOfDepartedHost(mapEventId, abandonedEvent);
        }

        // A returner waiting on the departed host's flush ack still gets served, from the reset pointers above.
        ServePendingReturnsAwaitingHost(mapEventId, controllerId);
    }

    // The party-visibility handler still has the peer-to-player mapping when a disconnect begins. This signal
    // covers a player whose party is in the MapEvent but who dropped before joining the mission instance. A
    // player that already withdrew keeps its party out of the host's hands, and at sea a disconnect withdraws.
    private void Handle_PlayerDisconnectedFromMapEvent(MessagePayload<PlayerDisconnectedFromMapEvent> payload)
    {
        if (ModInformation.IsClient) return;

        var controllerId = payload.What.ControllerId;
        var mapEvent = payload.What.MapEvent;
        if (mapEvent == null || !objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId)) return;
        bool hasAssignment = hostRegistry.TryGet(mapEventId, out var assignment);
        if (!battleRuntimeStates.ContainsKey(mapEventId) && !hasAssignment) return;

        MarkDeparted(mapEventId, controllerId);
        CancelPendingReturns(mapEventId, controllerId);
        if (!hasAssignment)
            ElectAwaitingHideoutHost(mapEventId, mapEvent, controllerId);
        if (HasWithdrawn(mapEventId, controllerId))
        {
            Logger.Information("[BattleHost] {Controller} disconnected after withdrawing from battle {MapEventId}; its parties stay out of the host's reserve scope",
                controllerId, mapEventId);
            DropHeldRequest(mapEventId, mapEvent, controllerId);
            return;
        }

        if (retentionPolicy.DisconnectWithdraws(mapEventId))
        {
            WithdrawPartyReserves(mapEventId, mapEvent, controllerId);
            DropHeldRequest(mapEventId, mapEvent, controllerId);
            return;
        }

        bool newlyAbsent = MarkAbsent(mapEventId, controllerId);
        // A hold only exists before any host, so an election it releases here already sees the absence above.
        DropHeldRequest(mapEventId, mapEvent, controllerId);
        if (!newlyAbsent || !hasAssignment) return;
        if (assignment.HostControllerId == controllerId) return;

        RefreshHostAfterMemberDrop(mapEventId, mapEvent, assignment.HostControllerId, controllerId);
    }

    /// <summary>[Client] Store the server's host assignment for this battle.</summary>
    private void Handle_NetworkBattleHostAssigned(MessagePayload<NetworkBattleHostAssigned> payload)
    {
        if (ModInformation.IsServer) return;

        GameThread.RunSafe(() => ApplyHostAssignment(payload.What), context: nameof(Handle_NetworkBattleHostAssigned));
    }

    private void ApplyHostAssignment(NetworkBattleHostAssigned message)
    {
        // Capture the host we knew before applying the update, so we can detect a migration TO us.
        string previousHost = null;
        bool wasLocalHost = false;
        if (hostRegistry.TryGet(message.MapEventId, out var previous))
        {
            // BR-102: assignments are ordered by their host epoch. One LOWER than what we already hold is a
            // stale/out-of-order broadcast (e.g. re-delivered around a migration) and must not overwrite the
            // newer assignment; an EQUAL epoch is a successor-line update for the same host and applies.
            if (message.Epoch < previous.Epoch)
            {
                Logger.Information("[BattleHost] Ignoring stale host assignment for {MapEventId}: epoch {Stale} < current {Current} (named {Host})",
                    message.MapEventId, message.Epoch, previous.Epoch, message.HostControllerId);
                return;
            }

            previousHost = previous.HostControllerId;
            wasLocalHost = previous.HostControllerId == controllerIdProvider.ControllerId;
        }

        var assignment = new BattleHostAssignment(
            message.HostControllerId,
            message.SuccessorControllerIds ?? Array.Empty<string>(),
            message.Epoch);
        hostRegistry.Set(message.MapEventId, assignment);
#if DEBUG
        ReleaseFixtureMissionReady(message);
#endif
        messageBroker.Publish(this, new BattleHostAssignmentApplied(message));

        bool isLocalHost = message.HostControllerId == controllerIdProvider.ControllerId;
        if (isLocalHost && (!wasLocalHost || previous?.Epoch != message.Epoch))
            messageBroker.Publish(this, new BattleHostAuthorityAcquired(message.MapEventId));

        Logger.Information("[BattleHost] Battle {MapEventId} host is {Host}{IsMe} at epoch {Epoch} (successors: {Successors})",
            message.MapEventId,
            message.HostControllerId,
            hostRegistry.IsHost(message.MapEventId) ? " (this client)" : "",
            message.Epoch,
            string.Join(", ", assignment.SuccessorControllerIds));

        // Every peer advances each affected agent from its own canonical authority revision. Only the
        // promoted peer revives the adopted AI.
        if (previousHost != null && previousHost != message.HostControllerId)
        {
            messageBroker.Publish(this, new BattleHostMigrated(
                message.MapEventId,
                previousHost,
                message.HostControllerId,
                message.Epoch));

            if (isLocalHost)
                Logger.Information("[BattleHost] Became host of {MapEventId} via migration from {Old}", message.MapEventId, previousHost);
        }
    }

    // True if the requesting controller's player party is in this map event. Defends against a stale or
    // cross-battle request electing a non-participant. Server-authoritative.
    private bool IsRequesterInBattle(MapEvent mapEvent, string requesterId)
    {
        foreach (var player in playerManager.Players)
        {
            if (player.ControllerId != requesterId)
                continue;
            return objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party)
                && mapEvent.FindMapEventParty(party.Party) != null;
        }
        return false;
    }

    // [Server, game thread] Whether the controller withdrew from this battle and has not entered it again.
    private bool HasWithdrawn(string mapEventId, string controllerId) =>
        battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState) && runtimeState.WithdrawnControllers.Contains(controllerId);

    private BattleRuntimeState GetOrCreateRuntimeState(string mapEventId)
    {
        if (battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            return runtimeState;

        runtimeState = new BattleRuntimeState();
        battleRuntimeStates[mapEventId] = runtimeState;
        return runtimeState;
    }

    // [Server, game thread] A member was marked absent without withdrawing: its parties fall into the host's
    // reserve scope until it returns (see HandleControllerReturn).
    private bool MarkAbsent(string mapEventId, string controllerId)
    {
        if (string.IsNullOrEmpty(controllerId)) return false;

        var runtimeState = GetOrCreateRuntimeState(mapEventId);
        if (runtimeState.AbsentControllers.Contains(controllerId)) return false;

        // Adoption persists even if the new host has not requested its reserves before the owner returns.
        if (objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent))
            foreach (var side in BuildOwnedReserves(mapEventId, mapEvent, controllerId, includeEmptySides: false))
                foreach (var party in side.Parties)
                    runtimeState.HostGrantedParties.Add(party.PartyId);

        runtimeState.AbsentControllers.Add(controllerId);
        Logger.Information("[BattleHost] {Controller} was marked absent from battle {MapEventId}; its parties fall to the host's reserve scope until it returns",
            controllerId, mapEventId);
        return true;
    }

    private void SendReturningTroops(BattleRuntimeState state, string mapEventId, string controllerId,
        BattleSideEnum side, long deadline, IEnumerable<string> partyIds)
    {
        var parties = partyIds.Select(id => new ReturningParty(id,
                ledger.GetRemaining(mapEventId, id).Select(entry => entry.Seed).ToArray()))
            .Where(party => party.Seeds.Length > 0).ToArray();
        var previous = state.ReturningTroops.Find(w => w.ControllerId == controllerId && w.Side == side);
        if (previous == null && parties.Length == 0) return;
        // A flush can only advance the pointers of these same parties.
        if (previous != null && previous.DeadlineUtcTicks == deadline
            && previous.Parties.Sum(p => p.Seeds.Length) == parties.Sum(p => p.Seeds.Length)) return;

        PublishReturn(state, new NetworkBattleReturn(mapEventId, controllerId, side, deadline, parties));
    }

    private void PublishReturn(BattleRuntimeState state, NetworkBattleReturn message)
    {
        state.ReturningTroops.RemoveAll(w => w.ControllerId == message.ControllerId && w.Side == message.Side);
        if (message.Parties?.Length > 0) state.ReturningTroops.Add(message);
        foreach (var member in state.PresentControllers)
            if (playerManager.TryGetPeer(member, out var peer))
                network.Send(peer, message);
    }

    private void Handle_NetworkBattleReturn(MessagePayload<NetworkBattleReturn> payload)
    {
        var message = payload.What;
        GameThread.RunSafe(() =>
        {
            if (ModInformation.IsClient)
            {
                CoopTroopSupplierRegistry.ApplyReturn(message, controllerIdProvider.ControllerId == message.ControllerId);
                return;
            }

            if (message.Parties?.Length > 0 || payload.Who is not NetPeer peer
                || !hostRegistry.TryGet(message.MapEventId, out var assignment)
                || !playerManager.TryGetPeer(assignment.HostControllerId, out var host) || !ReferenceEquals(host, peer)
                || !battleRuntimeStates.TryGetValue(message.MapEventId, out var state)
                || !state.ReturningTroops.Any(w => w.ControllerId == message.ControllerId && w.Side == message.Side
                    && w.DeadlineUtcTicks == message.DeadlineUtcTicks)) return;
            PublishReturn(state, message);
        }, context: nameof(Handle_NetworkBattleReturn));
    }

    // A controller entering the battle is present again, which also ends an earlier withdrawal.
    private void MarkPresent(string mapEventId, string controllerId)
    {
        var runtimeState = GetOrCreateRuntimeState(mapEventId);
        if (runtimeState.PresentControllers.Add(controllerId) && playerManager.TryGetPeer(controllerId, out var peer))
            foreach (var wait in runtimeState.ReturningTroops)
                if (wait.DeadlineUtcTicks > DateTime.UtcNow.Ticks) network.Send(peer, wait);
        runtimeState.WithdrawnControllers.Remove(controllerId);
        runtimeState.DepartedControllers.Remove(controllerId);
    }

    private void TrackOfflineControllersInHostScope(string mapEventId, MapEvent mapEvent,
        ISet<string> present)
    {
        BattleRuntimeState runtimeState = null;
        foreach (var player in playerManager.Players)
        {
            if (present.Contains(player.ControllerId) || !IsRequesterInBattle(mapEvent, player.ControllerId))
                continue;

            runtimeState ??= GetOrCreateRuntimeState(mapEventId);
            runtimeState.HostOwnedOfflineControllers.Add(player.ControllerId);
        }
    }

    private void MarkDeparted(string mapEventId, string controllerId)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState)) return;
        runtimeState.PresentControllers.Remove(controllerId);
        foreach (var wait in runtimeState.ReturningTroops.Where(w => w.ControllerId == controllerId).ToArray())
            PublishReturn(runtimeState, new NetworkBattleReturn(mapEventId, controllerId, wait.Side, 0));
        runtimeState.DeferredHealthGrants.Remove(controllerId);
        runtimeState.DepartedControllers.Add(controllerId);
    }

    private void RefreshHostAfterMemberDrop(string mapEventId, MapEvent mapEvent, string hostControllerId,
        string droppedControllerId)
    {
        if (!battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState)
            || runtimeState.HostEndpoint == null
            || runtimeState.HostEndpoint.ControllerId != hostControllerId)
        {
            Logger.Warning("[BattleHost] Cannot push reserve adoption for {Dropped} in {MapEventId}: no live peer recorded for host {Host}",
                droppedControllerId, mapEventId, hostControllerId);
            return;
        }

        var host = runtimeState.HostEndpoint;
        network.Send(host.Peer, new NetworkBattleReserveOwnershipExpanded(mapEventId));
        SendOwnedReserves(mapEventId, mapEvent, host.Peer, hostControllerId, includeEmptySides: true);
        Logger.Information("[BattleHost] Pushed {Dropped}'s remaining reserves to host {Host} in {MapEventId}",
            droppedControllerId, hostControllerId, mapEventId);
    }

    // [Server, game thread] The battle instance ended (empty, or a hideout abandoned without a host): drop its per-battle
    // bookkeeping and the host's result with it. Pending returns die too; the succession keeps the epoch watermark.
    private void ClearBattleRecords(string mapEventId)
    {
        battleRuntimeStates.Remove(mapEventId);
        preferredHostHold.Clear(mapEventId);
        succession.ForgetResult(mapEventId);
    }

    private bool TryFinalizeEmptyFieldBattle(string mapEventId, MapEvent mapEvent)
    {
        if (!mapEvent.IsFieldBattle || !reserveBuilder.HasEmptySide(mapEvent))
            return false;

        Logger.Warning("[BattleHost] Finalizing field battle {MapEventId}: the authoritative reserve has an empty side",
            mapEventId);
        messageBroker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
        return true;
    }

    private bool TryFinalizeAbandonedHideout(string mapEventId, MapEvent mapEvent)
    {
        if (mapEvent?.EventType != MapEvent.BattleTypes.Hideout || mapEvent.BattleState != BattleState.None)
            return false;

        // With no surviving mission host, the native hideout phase cannot be resumed.
        hostRegistry.Remove(mapEventId);
        if (ServerBattleModeArbiter.ReleaseMission(mapEventId))
            network.SendAll(new NetworkBattleModeSet(mapEventId, (int)BattleStartMode.Unclaimed));
        ClearBattleRecords(mapEventId);
        messageBroker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
        return true;
    }

    private void ElectHost(string mapEventId, MapEvent mapEvent, string hostControllerId)
    {
        if (battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            runtimeState.HideoutHostCandidates.Clear();
        // BR-102: epoch 1 for a fresh battle, or one past the last generation if this map event was abandoned and re-entered.
        var assignment = succession.Elect(mapEventId, hostControllerId, mapEvent.IsNavalMapEvent);
        Logger.Information("[BattleHost] Elected host {Host} for battle {MapEventId} at epoch {Epoch}",
            hostControllerId, mapEventId, assignment.Epoch);
    }

    // [Server, game thread] A hideout battle waits for its assault leader while that player is still connected and taking part,
    // and never when the leader is the player asking or the one leaving
    private bool ShouldAwaitHideoutLeader(string mapEventId, MapEvent mapEvent, string controllerId)
    {
        if (!mapEvent.IsHideoutBattle) return false;
        var leaderParty = mapEvent.AttackerSide?.LeaderParty?.MobileParty;
        if (leaderParty == null) return false;

        foreach (var player in playerManager.Players)
        {
            if (!objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party) || party != leaderParty)
                continue;

            // A hideout departure never marks the leader withdrawn, so a retreat only shows up as departed
            bool gone = battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState)
                && (runtimeState.AbsentControllers.Contains(player.ControllerId)
                    || runtimeState.DepartedControllers.Contains(player.ControllerId));
            return player.ControllerId != controllerId && playerManager.IsConnected(player) && !gone;
        }

        return false;
    }

    // [Server, game thread] The assault leader left before hosting, so the earliest waiting player hosts instead of hanging
    private void ElectAwaitingHideoutHost(string mapEventId, MapEvent mapEvent, string departedControllerId)
    {
        if (mapEvent == null || hostRegistry.TryGet(mapEventId, out _) ||
            !battleRuntimeStates.TryGetValue(mapEventId, out var runtimeState))
            return;

        var candidates = runtimeState.HideoutHostCandidates;
        candidates.RemoveAll(candidate => candidate.ControllerId == departedControllerId);
        if (candidates.Count == 0 || ShouldAwaitHideoutLeader(mapEventId, mapEvent, departedControllerId))
            return;

        TryElectFirstHideoutCandidate(mapEventId, mapEvent, runtimeState);
    }

    // [Server, game thread] Elects the earliest waiting player still connected; a waiter whose peer already cleared
    // (its departure not run yet) is dropped, and with nobody left no one is elected
    private bool TryElectFirstHideoutCandidate(string mapEventId, MapEvent mapEvent, BattleRuntimeState runtimeState)
    {
        var candidates = runtimeState.HideoutHostCandidates;
        candidates.RemoveAll(candidate => candidate.Peer == null
            || !playerManager.TryGetPlayer(candidate.Peer, out var player) || !playerManager.IsConnected(player));
        if (candidates.Count == 0) return false;

        var host = candidates[0];
        ElectHost(mapEventId, mapEvent, host.ControllerId);
        RememberHostPeer(mapEventId, host.ControllerId, host.Peer);
        SendOwnedReserves(mapEventId, mapEvent, host.Peer, host.ControllerId, includeEmptySides: true);
        return true;
    }
}
