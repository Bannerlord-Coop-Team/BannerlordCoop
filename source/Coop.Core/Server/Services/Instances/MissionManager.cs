using Common.Logging;
using Common.Network;
using Common.Network.Data;
using GameInterface.Services.Missions;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;

namespace Coop.Core.Server.Services.Instances;

/// <summary>
/// Co-hosted NAT-punch rendezvous for P2P mission instances (taverns etc.). Instance ids are derived
/// client-side from (settlement, location), so co-located clients independently arrive at the same id.
/// The server simply introduces every peer that punches into a given instance to the others, creating
/// the instance on the first punch — there is no server-issued assignment.
/// </summary>
public interface IMissionManager
{
    /// <summary>
    /// Handle a NAT-introduction request: introduce the requesting peer to every other peer already
    /// punched into the same instance. The opaque token was issued on the requesting campaign session;
    /// the discovery response supplies a separate controller/instance <see cref="ConnectionToken"/>.
    /// </summary>
    void HandleIntroductionRequest(NatPunchModule natPunchModule, IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token);

    /// <summary>Authorize one NAT punch on the requesting campaign session.</summary>
    bool TryAuthorizeIntroduction(NetPeer peer, string controllerId, string instanceId, Guid requestId, out string token);

    /// <summary>
    /// Resolve a relay target only when source and target are current members of the named instance, naming the
    /// source's controller and credential so the receiver can gate the forwarded payload on its own view of membership.
    /// </summary>
    bool TryGetRelayTarget(NetPeer sourcePeer, string instanceId, string controllerId,
        out NetPeer peer, out (string ControllerId, Guid PeerCredential) source);

    /// <summary>Immediately fence relay traffic tied to a peer before its queued leave or disconnect.</summary>
    void RevokeRelay(NetPeer peer);

    /// <summary>
    /// Record that <paramref name="controllerId"/> has entered <paramref name="instanceId"/>, mapping it to
    /// the connection the announcement arrived on (<paramref name="peer"/>) so the relay fallback can reach
    /// it. Creates the instance if this is its first member. Driven by a client <c>MissionEntered</c>.
    /// Returns false after result finalization claimed the instance. The result reports every membership
    /// change made atomically before the new entry.
    /// </summary>
    bool TryEnterMission(
        NetPeer peer,
        string controllerId,
        string instanceId,
        out MissionEntryResult result);

    /// <summary>
    /// Record that <paramref name="controllerId"/> (on <paramref name="peer"/>) has left
    /// <paramref name="instanceId"/>, dropping it from the relay routing table. Returns false unless that
    /// exact authoritative membership existed; otherwise returns the membership actually removed.
    /// </summary>
    bool TryLeaveMission(NetPeer peer, string controllerId, string instanceId, out MissionDeparture departure);

    /// <summary>
    /// Drop every membership and punch endpoint still tied to <paramref name="peer"/> after a disconnect.
    /// </summary>
    IReadOnlyList<MissionDeparture> HandleDisconnect(NetPeer peer);

    /// <summary>
    /// The controllers currently routed through <paramref name="instanceId"/> (relay-fallback membership).
    /// Returns false if the instance is unknown.
    /// </summary>
    bool TryGetControllers(string instanceId, out IReadOnlyCollection<string> controllers);

    /// <summary>A snapshot of every current membership: the controller, the instance it is in and the connection it is on.</summary>
    IReadOnlyList<(string controllerId, string instanceId, NetPeer peer)> GetMembers();

    /// <summary>
    /// Atomically fences entry when the current controllers still match the result decision's snapshot.
    /// </summary>
    bool TryBeginActiveInstanceConclusion(
        string instanceId,
        IReadOnlyCollection<string> expectedControllers);

    /// <summary>
    /// Atomically begins finalizing an empty instance while entry is fenced.
    /// </summary>
    bool TryBeginEmptyInstanceConclusion(string instanceId);

    /// <summary>Commits a successful conclusion or rolls its entry fence back after a failed apply.</summary>
    bool CompleteInstanceConclusion(string instanceId, bool succeeded);

    /// <summary>
    /// Ends a concluding instance's entry fence without recording a conclusion, so the battle's next stage (the siege
    /// keep after the walls) can open a mission on the same instance id.
    /// </summary>
    bool ReleaseInstanceForNextStage(string instanceId);

    /// <summary>
    /// Hands over every instance whose conclusion was rolled back after its deadline, so the coordinator
    /// can recover it. Each instance is handed over once.
    /// </summary>
    IReadOnlyList<string> TakeExpiredConclusions();

    /// <summary>
    /// Hands over one rolled-back instance, so a result that arrives after its own claim timed out is
    /// recovered instead of being dropped as stale.
    /// </summary>
    bool TryTakeExpiredConclusion(string instanceId);

    /// <summary>Read-only snapshot of the instance counts.</summary>
    MissionManagerDiagnostics GetDiagnostics();
}

/// <summary>Counts of the mission-manager state that can grow while a server runs.</summary>
public readonly struct MissionManagerDiagnostics
{
    public int ActiveInstances { get; }
    public int MembershipBackedInstances { get; }
    public int NatOnlyInstances { get; }
    public int PunchEndpoints { get; }
    public int ConcludingInstances { get; }
    public int ConclusionTombstones { get; }
    public int RolledBackConclusions { get; }
    public long ExpiredEntries { get; }

    public MissionManagerDiagnostics(
        int activeInstances,
        int membershipBackedInstances,
        int natOnlyInstances,
        int punchEndpoints,
        int concludingInstances,
        int conclusionTombstones,
        int rolledBackConclusions,
        long expiredEntries)
    {
        ActiveInstances = activeInstances;
        MembershipBackedInstances = membershipBackedInstances;
        NatOnlyInstances = natOnlyInstances;
        PunchEndpoints = punchEndpoints;
        ConcludingInstances = concludingInstances;
        ConclusionTombstones = conclusionTombstones;
        RolledBackConclusions = rolledBackConclusions;
        ExpiredEntries = expiredEntries;
    }
}

public enum MissionEntryStatus
{
    Entered,
    Reconnected,
    Unchanged,
}

public sealed class MissionEntryResult
{
    public string ControllerId { get; }
    public string InstanceId { get; }
    public MissionEntryStatus Status { get; }
    public Guid PeerCredential { get; }
    public IReadOnlyList<(string controllerId, NetPeer peer, Guid peerCredential)> ExistingMembers { get; }
    public IReadOnlyList<MissionDeparture> PreviousDepartures { get; }
    public bool IsFirstMember { get; }

    public MissionEntryResult(
        string controllerId,
        string instanceId,
        MissionEntryStatus status,
        Guid peerCredential,
        IReadOnlyList<(string controllerId, NetPeer peer, Guid peerCredential)> existingMembers,
        IReadOnlyList<MissionDeparture> previousDepartures,
        bool isFirstMember)
    {
        ControllerId = controllerId;
        InstanceId = instanceId;
        Status = status;
        PeerCredential = peerCredential;
        ExistingMembers = existingMembers;
        PreviousDepartures = previousDepartures;
        IsFirstMember = isFirstMember;
    }
}

public sealed class MissionDeparture
{
    public string ControllerId { get; }
    public string InstanceId { get; }
    public IReadOnlyList<(string controllerId, NetPeer peer)> RemainingMembers { get; }
    public bool IsInstanceEmpty => RemainingMembers.Count == 0;

    public MissionDeparture(
        string controllerId,
        string instanceId,
        IReadOnlyList<(string controllerId, NetPeer peer)> remainingMembers)
    {
        ControllerId = controllerId;
        InstanceId = instanceId;
        RemainingMembers = remainingMembers;
    }
}

/// <inheritdoc cref="IMissionManager"/>
public class MissionManager : IMissionManager, IMissionMembershipRegistry
{
    private static readonly ILogger Logger = LogManager.GetLogger<MissionManager>();

    private readonly object gate = new object();
    private readonly IPlayerManager playerManager;
    private readonly Dictionary<string, MissionInstance> byInstanceId = new Dictionary<string, MissionInstance>();
    private readonly Dictionary<NetPeer, MissionMembership> byPeer = new Dictionary<NetPeer, MissionMembership>();
    private readonly Dictionary<string, MissionMembership> byController = new Dictionary<string, MissionMembership>();
    private readonly Dictionary<NetPeer, long> relayRevocationCounts = new Dictionary<NetPeer, long>();
    private readonly Dictionary<string, MissionInstance> pendingEmptyInstances = new Dictionary<string, MissionInstance>();
    // Both conclusion sets carry the time they were recorded, so each one can expire.
    private readonly Dictionary<string, DateTime> concludingInstances = new Dictionary<string, DateTime>();
    private readonly Dictionary<string, DateTime> concludedInstances = new Dictionary<string, DateTime>();
    private readonly Dictionary<string, IntroductionAuthorization> introductionAuthorizations = new();
    // Retired peers cannot authorize again, without retaining every disconnected socket for the session.
    private readonly ConditionalWeakTable<NetPeer, object> disconnectedPeers = new();
    private readonly Dictionary<string, DateTime> expiredConclusions = new Dictionary<string, DateTime>();
    private long expiredEntryCount;
    private DateTime lastDiagnosticsUtc;

    /// <summary>How long a punch endpoint may wait for its mission entry before it expires.</summary>
    internal TimeSpan PunchEndpointLease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a finished instance keeps rejecting delayed duplicates, matching the longest a late
    /// message can still be on its way (<see cref="NetworkJoinLimits.CampaignEntryTimeout"/>).
    /// </summary>
    internal TimeSpan ConclusionRetention { get; set; } = NetworkJoinLimits.CampaignEntryTimeout;

    /// <summary>How long a conclusion may stay in flight before it is rolled back.</summary>
    internal TimeSpan ConclusionDeadline { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Upper bound on retained conclusions, whatever the rate missions finish at.</summary>
    private const int MaxConcludedInstances = 4096;

    /// <summary>How often the counts above are written out while nothing is expiring.</summary>
    private static readonly TimeSpan DiagnosticsInterval = TimeSpan.FromMinutes(5);

    /// <summary>Latest mission punch authorization for one controller's campaign session.</summary>
    private sealed class IntroductionAuthorization
    {
        public NetPeer Peer { get; }
        public Guid RequestId { get; }
        public string Token { get; }
        public ConnectionToken DiscoveryToken { get; }
        public bool Punched { get; set; }

        public IntroductionAuthorization(NetPeer peer, Guid requestId, ConnectionToken discoveryToken)
        {
            Peer = peer;
            RequestId = requestId;
            Token = Guid.NewGuid().ToString("N");
            DiscoveryToken = discoveryToken;
        }
    }

    public MissionManager(IPlayerManager playerManager)
    {
        if (playerManager == null) throw new ArgumentNullException(nameof(playerManager));
        this.playerManager = playerManager;
    }

    public bool TryAuthorizeIntroduction(
        NetPeer peer, string controllerId, string instanceId, Guid requestId, out string token)
    {
        token = null;
        if (peer == null || string.IsNullOrEmpty(controllerId) || string.IsNullOrEmpty(instanceId) ||
            requestId == Guid.Empty)
            return false;

        if (controllerId.Length + instanceId.Length + 1 > NatPunchModule.MaxTokenLength ||
            controllerId.Contains("%") || instanceId.Contains("%"))
        {
            Logger.Warning("Cannot authorize mission discovery whose identity exceeds the NAT token format");
            return false;
        }

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if (disconnectedPeers.TryGetValue(peer, out _) || IsConclusionFenced(instanceId) ||
                !playerManager.TryGetPeer(controllerId, out var currentPeer) ||
                !ReferenceEquals(currentPeer, peer))
                return false;

            Guid peerCredential = Guid.Empty;
            if (byPeer.TryGetValue(peer, out var membership) &&
                membership.ControllerId == controllerId && membership.Instance.Id == instanceId)
                peerCredential = membership.PeerCredential;
            if (controllerId.Length + instanceId.Length + 1 + (peerCredential == Guid.Empty ? 0 : 33)
                > NatPunchModule.MaxTokenLength)
                return false;

            if (!introductionAuthorizations.TryGetValue(controllerId, out var authorization) ||
                !ReferenceEquals(authorization.Peer, peer) || authorization.RequestId != requestId ||
                authorization.DiscoveryToken.InstanceId != instanceId ||
                authorization.DiscoveryToken.PeerCredential != peerCredential)
            {
                authorization = new IntroductionAuthorization(peer, requestId,
                    new ConnectionToken(controllerId, instanceId, peerCredential));
                introductionAuthorizations[controllerId] = authorization;
            }

            token = authorization.Token;
            return true;
        }
    }

    public void HandleIntroductionRequest(
        NatPunchModule natPunchModule, IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        if (!Guid.TryParseExact(token, "N", out _))
        {
            Logger.Warning("Discarding NAT introduction with unparseable token from {Endpoint}", remoteEndPoint);
            return;
        }

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            // Validation and insertion share the disconnect gate; a retired session cannot repunch.
            var authorization = introductionAuthorizations.Values.FirstOrDefault(candidate => candidate.Token == token);
            if (authorization == null || authorization.Punched ||
                disconnectedPeers.TryGetValue(authorization.Peer, out _) ||
                !playerManager.TryGetPeer(authorization.DiscoveryToken.ControllerId, out var campaignPeer) ||
                !ReferenceEquals(campaignPeer, authorization.Peer))
            {
                Logger.Debug("Ignoring NAT introduction without a current campaign authorization");
                return;
            }

            var connectionToken = authorization.DiscoveryToken;
            if (connectionToken.PeerCredential != Guid.Empty &&
                (!byPeer.TryGetValue(campaignPeer, out var membership) ||
                 membership.ControllerId != connectionToken.ControllerId ||
                 membership.Instance.Id != connectionToken.InstanceId ||
                 membership.PeerCredential != connectionToken.PeerCredential))
                return;

            string instanceId = connectionToken.InstanceId;
            if (IsConclusionFenced(instanceId))
            {
                Logger.Information("Ignoring NAT introduction for concluded instance {Instance}", instanceId);
                return;
            }

            // Instance identity stays client-derived; authorization only binds its punch to a campaign session.
            if (byInstanceId.TryGetValue(instanceId, out var instance) == false)
            {
                instance = new MissionInstance(instanceId);
                byInstanceId[instanceId] = instance;
                Logger.Information("Created instance {Instance} on first NAT punch from {Endpoint}",
                    instanceId, remoteEndPoint);
            }

            // A punch = (re)entering now. Drop any earlier slot for this controller or endpoint first,
            // so a replacement connection is not introduced to its own stale socket.
            RemoveControllerEndpointEverywhere(connectionToken.ControllerId);
            RemoveEndpointEverywhere(remoteEndPoint);

            foreach (var existing in instance.PunchEndpoints)
            {
                Logger.Information("Introducing {Newcomer} <-> {Existing} for instance {Instance}",
                    remoteEndPoint, existing.External, instanceId);

                natPunchModule.NatIntroduce(
                    existing.Internal, existing.External, // host side
                    localEndPoint, remoteEndPoint,        // newcomer side
                    connectionToken);
            }

            authorization.Punched = true;
            instance.PunchEndpoints.Add(new MissionInstance.Endpoints(
                connectionToken.ControllerId,
                campaignPeer,
                localEndPoint,
                remoteEndPoint,
                DateTime.UtcNow));
        }
    }

    public bool TryGetRelayTarget(NetPeer sourcePeer, string instanceId, string controllerId,
        out NetPeer peer, out (string ControllerId, Guid PeerCredential) source)
    {
        peer = null;
        source = default;

        if (sourcePeer == null || string.IsNullOrEmpty(instanceId))
            return false;

        if (string.IsNullOrEmpty(controllerId))
            return false;

        lock (gate)
        {
            if (!byPeer.TryGetValue(sourcePeer, out var sourceMembership) ||
                sourceMembership.Instance.Id != instanceId ||
                IsRelayRevoked(sourceMembership))
            {
                return false;
            }

            if (!byController.TryGetValue(controllerId, out var targetMembership) ||
                !ReferenceEquals(sourceMembership.Instance, targetMembership.Instance) ||
                IsRelayRevoked(targetMembership))
            {
                return false;
            }

            peer = targetMembership.Peer;
            source = (sourceMembership.ControllerId, sourceMembership.PeerCredential);
            return true;
        }
    }

    public void RevokeRelay(NetPeer peer)
    {
        if (peer == null)
            return;

        lock (gate)
        {
            relayRevocationCounts.TryGetValue(peer, out var count);
            relayRevocationCounts[peer] = count + 1;
        }
    }

    public bool TryEnterMission(
        NetPeer peer,
        string controllerId,
        string instanceId,
        out MissionEntryResult result)
    {
        result = null;
        if (peer == null || string.IsNullOrEmpty(controllerId) || string.IsNullOrEmpty(instanceId))
            return false;

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if (IsConclusionFenced(instanceId))
            {
                Logger.Information("Ignoring mission entry by {Controller} for concluded instance {Instance}",
                    controllerId, instanceId);
                return false;
            }

            byPeer.TryGetValue(peer, out var peerMembership);
            byController.TryGetValue(controllerId, out var controllerMembership);

            if (ReferenceEquals(peerMembership, controllerMembership) &&
                peerMembership != null &&
                peerMembership.Instance.Id == instanceId)
            {
                result = new MissionEntryResult(
                    controllerId,
                    instanceId,
                    MissionEntryStatus.Unchanged,
                    peerMembership.PeerCredential,
                    EntryMembers(peerMembership.Instance, controllerId),
                    Array.Empty<MissionDeparture>(),
                    isFirstMember: false);
                return true;
            }

            var previousDepartures = new List<MissionDeparture>();
            if (controllerMembership != null && controllerMembership.Instance.Id == instanceId)
            {
                if (peerMembership != null && !ReferenceEquals(peerMembership, controllerMembership))
                    previousDepartures.Add(RemoveMembership(peerMembership));

                byPeer.Remove(controllerMembership.Peer);
                controllerMembership.Peer = peer;
                controllerMembership.PeerCredential = CreatePeerCredential();
                byPeer[peer] = controllerMembership;

                var existingMembers = EntryMembers(controllerMembership.Instance, controllerId);
                result = new MissionEntryResult(
                    controllerId,
                    instanceId,
                    MissionEntryStatus.Reconnected,
                    controllerMembership.PeerCredential,
                    existingMembers,
                    previousDepartures,
                    isFirstMember: false);
                Logger.Information("Controller {Controller} replaced its peer in instance {Instance} with {Peer}",
                    controllerId, instanceId, peer);
                return true;
            }

            if (peerMembership != null)
                previousDepartures.Add(RemoveMembership(peerMembership));
            if (controllerMembership != null && !ReferenceEquals(controllerMembership, peerMembership))
                previousDepartures.Add(RemoveMembership(controllerMembership));

            if (byInstanceId.TryGetValue(instanceId, out var instance) == false)
            {
                instance = new MissionInstance(instanceId);
                byInstanceId[instanceId] = instance;
                Logger.Information("Created instance {Instance} on first mission entry by {Controller}",
                    instanceId, controllerId);
            }

            bool isFirstMember = instance.Memberships.Count == 0;
            var others = EntryMembers(instance);
            var membership = new MissionMembership(
                controllerId,
                peer,
                instance,
                CreatePeerCredential());
            instance.Memberships.Add(membership);
            byPeer[peer] = membership;
            byController[controllerId] = membership;

            Logger.Information("Controller {Controller} entered instance {Instance} on {Peer}",
                controllerId, instanceId, peer);

            result = new MissionEntryResult(
                controllerId,
                instanceId,
                MissionEntryStatus.Entered,
                membership.PeerCredential,
                others,
                previousDepartures,
                isFirstMember);
            return true;
        }
    }

    public bool TryLeaveMission(NetPeer peer, string controllerId, string instanceId, out MissionDeparture departure)
    {
        departure = null;
        if (peer == null)
            return false;

        lock (gate)
        {
            CompleteRelayRevocation(peer);

            if (string.IsNullOrEmpty(controllerId) || string.IsNullOrEmpty(instanceId))
                return false;

            if (!byPeer.TryGetValue(peer, out var membership) ||
                membership.ControllerId != controllerId ||
                membership.Instance.Id != instanceId)
            {
                Logger.Warning("Ignoring unmatched mission leave for instance {Instance} from {Controller}",
                    instanceId, controllerId);
                return false;
            }

            departure = RemoveMembership(membership);
            Logger.Information("Controller {Controller} left instance {Instance}", controllerId, instanceId);
            return true;
        }
    }

    public IReadOnlyList<MissionDeparture> HandleDisconnect(NetPeer peer)
    {
        if (peer == null)
            return Array.Empty<MissionDeparture>();

        lock (gate)
        {
            disconnectedPeers.GetValue(peer, _ => new object());
            foreach (var controllerId in introductionAuthorizations
                .Where(pair => ReferenceEquals(pair.Value.Peer, peer)).Select(pair => pair.Key).ToArray())
            {
                introductionAuthorizations.Remove(controllerId);
            }

            var staleMemberships = byInstanceId.Values
                .SelectMany(instance => instance.Memberships)
                .Where(membership => ReferenceEquals(membership.Peer, peer))
                .Distinct()
                .ToList();

            var departures = new List<MissionDeparture>(staleMemberships.Count);
            foreach (var membership in staleMemberships)
            {
                var departure = RemoveMembership(membership);
                departures.Add(departure);
                Logger.Information("Controller {Controller} disconnected from instance {Instance}",
                    departure.ControllerId, departure.InstanceId);
            }

            RemovePeerEndpointEverywhere(peer);
            CompleteRelayRevocation(peer);

            return departures;
        }
    }

    public bool IsControllerInMission(string controllerId)
    {
        if (controllerId == null)
            return false;

        lock (gate)
        {
            return byController.ContainsKey(controllerId);
        }
    }

    public bool IsInstanceOccupied(string instanceId)
    {
        if (instanceId == null)
            return false;

        lock (gate)
        {
            return byInstanceId.TryGetValue(instanceId, out var instance) && instance.Controllers.Count > 0;
        }
    }

    // Drop the instance record once both membership and punch state are empty. A NAT punch can arrive
    // before mission entry, so its shell must survive another member leaving. Caller holds the lock.
    private void PruneIfEmpty(MissionInstance instance)
    {
        if (instance.Memberships.Count > 0 || instance.PunchEndpoints.Count > 0)
            return;

        if (!byInstanceId.TryGetValue(instance.Id, out var current) || !ReferenceEquals(current, instance))
            return;

        byInstanceId.Remove(instance.Id);
        Logger.Information("Removed instance {Instance}: no members and no punch endpoints left", instance.Id);
    }

    public bool TryGetControllers(string instanceId, out IReadOnlyCollection<string> controllers)
    {
        lock (gate)
        {
            if (byInstanceId.TryGetValue(instanceId, out var instance) == false ||
                instance.Controllers.Count == 0)
            {
                controllers = Array.Empty<string>();
                return false;
            }

            // MissionInstance.Controllers already returns a snapshot array — safe to hand out.
            controllers = instance.Controllers;
            return true;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<(string controllerId, string instanceId, NetPeer peer)> GetMembers()
    {
        lock (gate)
        {
            return byController.Values
                .Select(membership => (membership.ControllerId, membership.Instance.Id, membership.Peer))
                .ToArray();
        }
    }

    public bool TryBeginEmptyInstanceConclusion(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
            return false;

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if ((byInstanceId.TryGetValue(instanceId, out var instance) && instance.Controllers.Count > 0) ||
                IsConclusionFenced(instanceId))
            {
                return false;
            }

            concludingInstances[instanceId] = DateTime.UtcNow;
            if (instance != null)
                pendingEmptyInstances[instanceId] = instance;
            byInstanceId.Remove(instanceId);
            return true;
        }
    }

    public bool TryBeginActiveInstanceConclusion(
        string instanceId,
        IReadOnlyCollection<string> expectedControllers)
    {
        if (string.IsNullOrEmpty(instanceId) || expectedControllers == null || expectedControllers.Count == 0)
            return false;

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if (!byInstanceId.TryGetValue(instanceId, out var instance) ||
                IsConclusionFenced(instanceId))
            {
                return false;
            }

            var currentControllers = instance.Controllers;
            if (currentControllers.Count != expectedControllers.Count ||
                currentControllers.Any(controllerId => !expectedControllers.Contains(controllerId)))
            {
                return false;
            }

            concludingInstances[instanceId] = DateTime.UtcNow;
            return true;
        }
    }

    public bool CompleteInstanceConclusion(string instanceId, bool succeeded)
    {
        if (string.IsNullOrEmpty(instanceId))
            return false;

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            return CompleteConclusion(instanceId, succeeded);
        }
    }

    /// <inheritdoc/>
    public bool ReleaseInstanceForNextStage(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
            return false;

        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if (!concludingInstances.Remove(instanceId))
                return false;

            RestorePendingEmptyInstance(instanceId);
            return true;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> TakeExpiredConclusions()
    {
        lock (gate)
        {
            PruneExpired(DateTime.UtcNow);
            if (expiredConclusions.Count == 0)
                return Array.Empty<string>();

            var expired = expiredConclusions.Keys.ToArray();
            expiredConclusions.Clear();
            return expired;
        }
    }

    /// <inheritdoc/>
    public bool TryTakeExpiredConclusion(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
            return false;

        lock (gate)
        {
            return expiredConclusions.Remove(instanceId);
        }
    }

    // The rollback path uses this directly: going through the public method would restart the
    // maintenance pass it is already running inside. Caller holds the lock.
    private bool CompleteConclusion(string instanceId, bool succeeded)
    {
        if (!concludingInstances.Remove(instanceId))
            return false;

        if (succeeded)
        {
            RecordConclusion(instanceId, DateTime.UtcNow);
            pendingEmptyInstances.Remove(instanceId);
            return true;
        }

        RestorePendingEmptyInstance(instanceId);
        return true;
    }

    // An instance that emptied while concluding goes back to the index unconcluded. Caller holds the lock.
    private void RestorePendingEmptyInstance(string instanceId)
    {
        if (!pendingEmptyInstances.TryGetValue(instanceId, out var emptyInstance)) return;

        byInstanceId[instanceId] = emptyInstance;
        pendingEmptyInstances.Remove(instanceId);
    }

    // Every entry point below runs this before it reads an index, because rolling back a stalled
    // conclusion puts its instance back into byInstanceId.
    internal void PruneExpired(DateTime utcNow)
    {
        lock (gate)
        {
            long removedBefore = expiredEntryCount;
            ExpirePunchEndpoints(utcNow);
            RollBackStalledConclusions(utcNow);
            PruneEmptyInstances();
            ExpireConclusions(utcNow);

            long removed = expiredEntryCount - removedBefore;
            if (removed == 0 && utcNow - lastDiagnosticsUtc < DiagnosticsInterval)
                return;

            lastDiagnosticsUtc = utcNow;
            var counts = GetDiagnostics();
            Logger.Information(
                "Mission state: dropped {Removed} ({Expired} in total), instances {Instances} " +
                "({WithMembers} with members, {NatOnly} NAT-only), punch endpoints {Endpoints}, " +
                "concluding {Concluding}, finished {Finished}, rolled back {RolledBack}",
                removed,
                counts.ExpiredEntries,
                counts.ActiveInstances,
                counts.MembershipBackedInstances,
                counts.NatOnlyInstances,
                counts.PunchEndpoints,
                counts.ConcludingInstances,
                counts.ConclusionTombstones,
                counts.RolledBackConclusions);
        }
    }

    // A punch from a controller that never entered the mission expires; a member's endpoint stays,
    // because later joiners are still introduced to it. Caller holds the lock.
    private void ExpirePunchEndpoints(DateTime utcNow)
    {
        foreach (var instance in byInstanceId.Values.Concat(pendingEmptyInstances.Values))
        {
            var members = new HashSet<string>(instance.Controllers);
            expiredEntryCount += instance.PunchEndpoints.RemoveAll(endpoint =>
                !members.Contains(endpoint.ControllerId) &&
                utcNow - endpoint.PunchedUtc >= PunchEndpointLease);
        }
    }

    // A conclusion whose result never arrived releases its fence like a failed one. Caller holds the lock.
    private void RollBackStalledConclusions(DateTime utcNow)
    {
        foreach (var instanceId in concludingInstances
            .Where(entry => utcNow - entry.Value >= ConclusionDeadline)
            .Select(entry => entry.Key)
            .ToArray())
        {
            Logger.Warning("Rolling back instance {Instance}: its conclusion did not report back in time",
                instanceId);
            CompleteConclusion(instanceId, succeeded: false);
            expiredConclusions[instanceId] = utcNow;
            expiredEntryCount++;
        }
    }

    // Replay protection is only needed while a delayed duplicate can still arrive. Caller holds the lock.
    private void ExpireConclusions(DateTime utcNow)
    {
        foreach (var instanceId in concludedInstances
            .Where(entry => utcNow - entry.Value >= ConclusionRetention)
            .Select(entry => entry.Key)
            .ToArray())
        {
            concludedInstances.Remove(instanceId);
            expiredEntryCount++;
        }

        foreach (var instanceId in expiredConclusions
            .Where(entry => utcNow - entry.Value >= ConclusionRetention)
            .Select(entry => entry.Key)
            .ToArray())
        {
            expiredConclusions.Remove(instanceId);
        }
    }

    // PruneIfEmpty itself only runs on the membership path, so a peer that only ever punched needs
    // this sweep. Caller holds the lock.
    private void PruneEmptyInstances()
    {
        foreach (var instance in byInstanceId.Values.ToArray())
        {
            PruneIfEmpty(instance);
        }
    }

    // Remember a finished instance so a delayed duplicate is still rejected, bounded by dropping the
    // oldest past the cap. Caller holds the lock.
    private void RecordConclusion(string instanceId, DateTime utcNow)
    {
        concludedInstances[instanceId] = utcNow;

        while (concludedInstances.Count > MaxConcludedInstances)
        {
            string oldest = concludedInstances.OrderBy(entry => entry.Value).First().Key;
            concludedInstances.Remove(oldest);
            expiredEntryCount++;
        }
    }

    // Read-only snapshot of everything that can grow. Caller may hold the lock.
    public MissionManagerDiagnostics GetDiagnostics()
    {
        lock (gate)
        {
            return new MissionManagerDiagnostics(
                byInstanceId.Count,
                byInstanceId.Values.Count(instance => instance.Memberships.Count > 0),
                byInstanceId.Values.Count(instance => instance.Memberships.Count == 0),
                byInstanceId.Values.Sum(instance => instance.PunchEndpoints.Count),
                concludingInstances.Count,
                concludedInstances.Count,
                expiredConclusions.Count,
                expiredEntryCount);
        }
    }

    // Caller holds gate when this is used from a mutation path.
    private bool IsConclusionFenced(string instanceId) =>
        concludingInstances.ContainsKey(instanceId) || concludedInstances.ContainsKey(instanceId);

    private bool IsRelayRevoked(MissionMembership membership) =>
        relayRevocationCounts.ContainsKey(membership.Peer);

    private void CompleteRelayRevocation(NetPeer peer)
    {
        if (!relayRevocationCounts.TryGetValue(peer, out var count))
            return;

        if (count == 1)
            relayRevocationCounts.Remove(peer);
        else
            relayRevocationCounts[peer] = count - 1;
    }

    // Snapshot the (controllerId, peer) pairs still routed through the instance. Caller holds the lock.
    private MissionDeparture RemoveMembership(MissionMembership membership)
    {
        membership.Instance.Memberships.Remove(membership);
        if (introductionAuthorizations.TryGetValue(membership.ControllerId, out var authorization) &&
            ReferenceEquals(authorization.Peer, membership.Peer) &&
            authorization.DiscoveryToken.InstanceId == membership.Instance.Id)
        {
            introductionAuthorizations.Remove(membership.ControllerId);
        }
        membership.Instance.PunchEndpoints.RemoveAll(e =>
            e.ControllerId == membership.ControllerId && ReferenceEquals(e.CampaignPeer, membership.Peer));

        if (byPeer.TryGetValue(membership.Peer, out var peerMembership) &&
            ReferenceEquals(peerMembership, membership))
        {
            byPeer.Remove(membership.Peer);
        }
        if (byController.TryGetValue(membership.ControllerId, out var controllerMembership) &&
            ReferenceEquals(controllerMembership, membership))
        {
            byController.Remove(membership.ControllerId);
        }

        var remaining = DepartureMembers(membership.Instance);
        PruneIfEmpty(membership.Instance);
        return new MissionDeparture(membership.ControllerId, membership.Instance.Id, remaining);
    }

    private static IReadOnlyList<(string controllerId, NetPeer peer, Guid peerCredential)> EntryMembers(
        MissionInstance instance,
        string excludedControllerId = null)
        => instance.Memberships
            .Where(member => member.ControllerId != excludedControllerId)
            .Select(member => (member.ControllerId, member.Peer, member.PeerCredential))
            .ToList();

    private static IReadOnlyList<(string controllerId, NetPeer peer)> DepartureMembers(
        MissionInstance instance)
        => instance.Memberships
            .Select(member => (member.ControllerId, member.Peer))
            .ToList();

    private Guid CreatePeerCredential()
    {
        Guid credential;
        do
        {
            credential = Guid.NewGuid();
        }
        while (byController.Values.Any(member => member.PeerCredential == credential));

        return credential;
    }

    // A controller and peer are each in at most one instance, so prior punch slots are stale on a new punch.
    private void RemoveControllerEndpointEverywhere(string controllerId)
    {
        foreach (var instance in byInstanceId.Values.Concat(pendingEmptyInstances.Values))
        {
            instance.PunchEndpoints.RemoveAll(e => e.ControllerId == controllerId);
        }
    }

    private void RemovePeerEndpointEverywhere(NetPeer peer)
    {
        foreach (var instance in byInstanceId.Values.Concat(pendingEmptyInstances.Values))
        {
            instance.PunchEndpoints.RemoveAll(e => ReferenceEquals(e.CampaignPeer, peer));
        }
    }

    private void RemoveEndpointEverywhere(IPEndPoint external)
    {
        foreach (var instance in byInstanceId.Values.Concat(pendingEmptyInstances.Values))
        {
            instance.PunchEndpoints.RemoveAll(e => e.External.Equals(external));
        }
    }
}
