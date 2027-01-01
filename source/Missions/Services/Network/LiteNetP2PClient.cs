using Common;
using Common.BattleBenchmark;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Data;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using GameInterface.Services.Entity;
using LiteNetLib;
#if DEBUG
using Missions.Agents.Packets;
using Missions.Diagnostics;
#endif
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Missions.Services.Network;

public class LiteNetP2PClient : INatPunchListener, INetEventListener, IUpdateable, IDisposable, IBattleNetwork
{
    private static readonly ILogger Logger = LogManager.GetLogger<LiteNetP2PClient>();
    public int ConnectedPeersCount => netManager.ConnectedPeersCount;
    public int Priority => 2;

    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;

    private readonly NetManager netManager;
    private readonly IRelayNetwork relayNetwork;
    private readonly IMissionContext missionContext;
    private readonly ICommonSerializer serializer;
    private readonly IMessageBroker messageBroker;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly ISteamMissionBridge steamBridge;
    private readonly IMovementPacketCompressor movementPacketCompressor;
    private readonly IReliableMessageBatcher<string> reliableMessageBatcher;
    private readonly Poller poller;

    private readonly object peerGate = new();
    private readonly Dictionary<string, ulong> controllerSteamIds = new();
    private readonly Dictionary<string, Guid> controllerPeerCredentials = new();
    private readonly Dictionary<NetPeer, string> pendingPeerControllers = new();
    private readonly Dictionary<NetPeer, string> mappedPeerControllers = new();
    private readonly Dictionary<NetPeer, ulong> peerSteamIds = new();
    private readonly Dictionary<NetPeer, Guid> peerCredentials = new();
    private readonly Dictionary<(string ControllerId, Guid PeerCredential), IPEndPoint> deferredNatIntroductions = new();
    private readonly HashSet<NetPeer> connectedPendingPeers = new();
    // Relay markers that arrived before their matching direct marker, keyed by stream id.
    private readonly Dictionary<Guid, string> receivedRelayMarkers = new();
    // Direct streams accepted from each sender, kept until their end message is checked.
    private readonly Dictionary<Guid, ReceivedDirectStream> receivedDirectStreams = new();
    // The current outbound stream id and ordered payload count for each controller.
    private readonly Dictionary<string, (Guid Id, long Count)> sentDirectStreams = new();
    internal static readonly TimeSpan RelayMarkerTimeout = TimeSpan.FromSeconds(60);
    private const int MaxPendingReliableBytesPerPeer = 16 * 1024 * 1024;
    internal const int MaxPendingReliablePayloadsPerPeer = 4096;
    // An admitted queue can outlive the socket. A reconnect at the same endpoint gets its own queue.
    private readonly Dictionary<NetPeer, PendingReliablePayloads> pendingReliablePayloads = new(ReferenceComparer<NetPeer>.Instance);
    private int pendingReliableBytes;
    private int pendingReliablePayloadCount;
    private readonly object relayPayloadBudgetGate = new();
    private readonly Dictionary<(string InstanceId, string ControllerId), int> relayPayloadBudgets = new();
    private readonly Func<IReceivePathDiagnostics> diagnosticsFactory;
    private readonly Dictionary<NetPeer, IReceivePathDiagnostics> receiveDiagnostics = new();
    private readonly Dictionary<string, IReceivePathDiagnostics> routeDiagnostics = new();
    private readonly IBattleBenchmarkRecorder battleBenchmark;
    private bool disposed;

    private string instanceId = null;
    private Guid localPeerCredential;
    private int instanceGeneration;
    private Guid introductionRequestId;

    private enum ReliablePayloadDrainOwner
    {
        DirectPoller,
        AwaitingMembership,
        AwaitingRelay,
        RelayReleased,
    }

    private sealed class PendingReliablePayloads
    {
        public readonly Queue<(byte[] Data, DeliveryMethod Method)> Payloads = new();
        public int Bytes;
        // Set on disconnect or promotion of a pending socket until its membership is confirmed.
        public (string ControllerId, Guid Credential, ulong SteamId)? AwaitingMembership;
        // The socket is gone, but its accepted payloads can still be released.
        public bool Disconnected;
        // The stream that controls this queue: held until its relay marker arrives, then drained only by calls that pass its id.
        public ReceivedDirectStream WaitingStream;
        // The owner follows the stream state, so a held queue cannot get out of sync with its marker.
        public ReliablePayloadDrainOwner DrainOwner
        {
            get
            {
                if (AwaitingMembership.HasValue) return ReliablePayloadDrainOwner.AwaitingMembership;
                if (WaitingStream == null) return ReliablePayloadDrainOwner.DirectPoller;
                return WaitingStream.RelayMarkerReceived
                    ? ReliablePayloadDrainOwner.RelayReleased
                    : ReliablePayloadDrainOwner.AwaitingRelay;
            }
        }
    }

    internal Func<long> GetTimestamp { get; set; } = Stopwatch.GetTimestamp;
    internal TimeSpan StreamEndTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Campaign controller identity used to map a mission peer to its player. Standalone mission flows
    /// initialize it lazily from launch arguments.
    /// </summary>
    private string ControllerId
    {
        get
        {
            if (string.IsNullOrEmpty(controllerIdProvider.ControllerId))
            {
                controllerIdProvider.SetControllerFromProgramArgs();
            }
            return controllerIdProvider.ControllerId;
        }
    }

    public INetworkConfig Config { get; }

    public LiteNetP2PClient(
        INetworkConfig config,
        IRelayNetwork relayNetwork,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IMessageBroker messageBroker,
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IControllerIdProvider controllerIdProvider,
        ISteamMissionBridge steamBridge,
        IMovementPacketCompressor movementPacketCompressor,
        IReliableMessageBatcher<string> reliableMessageBatcher,
        Func<IReceivePathDiagnostics> diagnosticsFactory,
        // Optional so the tests that build this client directly don't need a recorder.
        IBattleBenchmarkRecorder battleBenchmark = null)
    {
        if (diagnosticsFactory == null) throw new ArgumentNullException(nameof(diagnosticsFactory));
        this.diagnosticsFactory = diagnosticsFactory;
        Config = config;
        this.relayNetwork = relayNetwork;
        this.missionContext = missionContext;
        if (reliableMessageBatcher == null)
            throw new ArgumentNullException(nameof(reliableMessageBatcher));

        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.serializer = serializer;
        this.messageBroker = messageBroker;
        this.controllerIdProvider = controllerIdProvider;
        this.steamBridge = steamBridge;
        this.movementPacketCompressor = movementPacketCompressor;
        this.reliableMessageBatcher = reliableMessageBatcher;
        this.battleBenchmark = battleBenchmark;

        netManager = new NetManager(this)
        {
            // Pools each received reader after its callback, so receive paths must copy what they keep.
            AutoRecycle = true,
            NatPunchEnabled = true,
            DisconnectTimeout = (int)Config.DisconnectTimeout.TotalMilliseconds,
            PingInterval = (int)Config.PingInterval.TotalMilliseconds,
            ReconnectDelay = (int)Config.ReconnectDelay.TotalMilliseconds,
        };

        poller = new Poller(Update, TimeSpan.FromMilliseconds(1000 / 120));
        netManager.NatPunchModule.Init(this);

        messageBroker.Subscribe<NetworkMissionCredentialIssued>(Handle_MissionCredentialIssued);
        messageBroker.Subscribe<NetworkMissionIntroductionAuthorized>(Handle_IntroductionAuthorized);
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Subscribe<NetworkMissionDirectStreamStarted>(Handle_MissionDirectStreamStarted);
        messageBroker.Subscribe<NetworkMissionDirectStreamEnded>(Handle_MissionDirectStreamEnded);
        messageBroker.Subscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
        steamBridge.PeerDisconnected += Handle_SteamPeerDisconnected;
        reliableMessageBatcher.AggregateSent += RecordAggregateSent;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        messageBroker.Unsubscribe<NetworkMissionCredentialIssued>(Handle_MissionCredentialIssued);
        messageBroker.Unsubscribe<NetworkMissionIntroductionAuthorized>(Handle_IntroductionAuthorized);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Unsubscribe<NetworkMissionDirectStreamStarted>(Handle_MissionDirectStreamStarted);
        messageBroker.Unsubscribe<NetworkMissionDirectStreamEnded>(Handle_MissionDirectStreamEnded);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
        steamBridge.PeerDisconnected -= Handle_SteamPeerDisconnected;
        reliableMessageBatcher.AggregateSent -= RecordAggregateSent;
        Stop();
    }

    /// <summary>Opens the mission socket on the configured bind address once, then points the Steam bridge at it.</summary>
    public void Start()
    {
        if (netManager.IsRunning == false)
        {
            Logger.Debug("Starting P2P Client");
            netManager.Start(Config.BindAddressIPv4, Config.BindAddressIPv6, 0);
            poller.Start();
        }

        steamBridge.Start(netManager.LocalPort);
    }

    public void Stop()
    {
        Logger.Debug("Stopping P2P Client");
        DisconnectPeers();
        poller.Stop();
        netManager.Stop();
    }

    /// <summary>
    /// Drop all peers but keep the socket/poller running, so the client is reused across locations
    /// without a fragile Stop/Start (which churns the port and re-enters the Poller). The poller stays
    /// up so OnPeerDisconnected is still delivered.
    /// </summary>
    public void DisconnectPeers()
    {
        Logger.Debug("Disconnecting P2P peers (keeping socket alive)");
        // Give queued reliable sends a chance to drain before DisconnectAll cuts the connections.
        FlushReliableSends();
        lock (peerGate)
        {
            EndDiagnostics("disconnect-all");
            instanceId = null;
            localPeerCredential = Guid.Empty;
            introductionRequestId = Guid.Empty;
            instanceGeneration++;
            ResetReliableStreams();
        }
        netManager.DisconnectAll();
        steamBridge.Stop();

        lock (peerGate)
        {
            controllerSteamIds.Clear();
            controllerPeerCredentials.Clear();
            pendingPeerControllers.Clear();
            mappedPeerControllers.Clear();
            peerSteamIds.Clear();
            peerCredentials.Clear();
            deferredNatIntroductions.Clear();
            connectedPendingPeers.Clear();
            ResetReliableStreams();
            EndDiagnostics("disconnect-complete");
        }

        lock (relayPayloadBudgetGate)
        {
            relayPayloadBudgets.Clear();
        }

        reliableMessageBatcher.Clear();
    }

    // LiteNetLib 1.3.1 has no synchronous flush, so nudge the logic thread and wait (bounded) for each
    // connected peer's reliable queue to drain — a queued ReliableOrdered packet stays until acked, so
    // an empty queue means the leave was delivered. Runs on the game thread during mission teardown;
    // the cap keeps an unresponsive peer from hitching it for more than a frame or two.
    private void FlushReliableSends()
    {
        reliableMessageBatcher.FlushAll(
            _ => true,
            SendReliableMessagePayload);

        const int maxWaitMs = 100;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < maxWaitMs)
        {
            netManager.TriggerUpdate();

            bool pending = netManager.ConnectedPeerList.Any(peer =>
                peer.GetPacketsCountInReliableQueue(0, true) > 0 ||
                peer.GetPacketsCountInReliableQueue(0, false) > 0);

            if (pending == false) return;

            Thread.Sleep(2);
        }

        Logger.Warning("[LocationSync] Reliable send queue did not drain within {Ms}ms before disconnect", maxWaitMs);
    }

    public void Update(TimeSpan frameTime)
    {
        netManager.PollEvents();
        netManager.NatPunchModule.PollEvents();
        FailOverdueRelayMarkers();
        DrainPendingReliablePayloads();
        FlushPendingMessages();
    }

    internal void FlushPendingMessages()
    {
        reliableMessageBatcher.FlushAll(
            IsControllerConnected,
            SendReliableMessagePayload);
    }

    public void ConnectToInstance(string instanceId)
    {
        // The server issues the credential after it accepts NetworkMissionEntered. Until that reliable
        // response arrives this instance may receive socket callbacks, but none can be mapped.
        lock (peerGate)
        {
            EndDiagnostics("connect-instance");
            missionContext.BeginInstance(instanceId);
            this.instanceId = instanceId;
            localPeerCredential = Guid.Empty;
            instanceGeneration++;
            ResetReliableStreams();
            introductionRequestId = Guid.Empty;
        }
        steamBridge.Start(netManager.LocalPort);
    }

    private void Handle_MissionCredentialIssued(MessagePayload<NetworkMissionCredentialIssued> payload)
    {
        var issued = payload.What;
        if (issued.PeerCredential == Guid.Empty) return;

        Guid requestId;
        NetPeer[] trackedPeers = Array.Empty<NetPeer>();
        NetPeer[] mappedPeers = Array.Empty<NetPeer>();
        lock (peerGate)
        {
            if (issued.InstanceId != instanceId || issued.PeerCredential == localPeerCredential) return;

            if (localPeerCredential != Guid.Empty)
            {
                trackedPeers = pendingPeerControllers.Keys
                    .Concat(mappedPeerControllers.Keys)
                    .Distinct()
                    .ToArray();
                mappedPeers = mappedPeerControllers.Keys.ToArray();
                foreach (var peer in trackedPeers) RemovePeerTracking(peer, out _);
                ResetReliableStreams();
            }

            localPeerCredential = issued.PeerCredential;
            requestId = Config.IsTunneled ? Guid.Empty : Guid.NewGuid();
            introductionRequestId = requestId;
        }

        foreach (var peer in mappedPeers) missionContext.RemovePeer(peer);
        foreach (var peer in trackedPeers) netManager.DisconnectPeer(peer);

        // A tunneled campaign session cannot punch because the rendezvous observes only loopback pump
        // endpoints. Steam peer announcements can still establish the direct mission link.
        if (Config.IsTunneled) return;

        relayNetwork.SendAll(new NetworkRequestMissionIntroduction(issued.InstanceId, requestId));
    }

    private void Handle_IntroductionAuthorized(MessagePayload<NetworkMissionIntroductionAuthorized> payload)
    {
        var authorization = payload.What;
        lock (peerGate)
        {
            // A request id distinguishes even a leave and re-entry into the same location.
            if (introductionRequestId == Guid.Empty || authorization.RequestId != introductionRequestId ||
                authorization.InstanceId != instanceId)
                return;

            introductionRequestId = Guid.Empty;
            netManager.NatPunchModule.SendNatIntroduceRequest(relayNetwork.ServerEndpoint, authorization.Token);
        }
    }

    public void OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        // No requests on client
    }

    public void OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token)
    {
        if (ConnectionToken.TryParse(token, out var connectionToken) == false)
        {
            Logger.Warning("Unable to parse connection token: {tokenString}", token);
            return;
        }

        // The NAT token names the newcomer, so only existing members initiate the connection.
        if (connectionToken.ControllerId == ControllerId) return;

        lock (peerGate)
        {
            if (instanceId != connectionToken.InstanceId ||
                localPeerCredential == Guid.Empty)
            {
                return;
            }

            if (controllerPeerCredentials.TryGetValue(
                    connectionToken.ControllerId,
                    out var announcedCredential) &&
                announcedCredential != connectionToken.PeerCredential)
            {
                deferredNatIntroductions[(
                    connectionToken.ControllerId,
                    connectionToken.PeerCredential)] = targetEndPoint;
                return;
            }

            if (HasTrackedPeer(connectionToken.ControllerId, connectionToken.PeerCredential)) return;

            Logger.Information("Connecting P2P: {TargetEndPoint}", targetEndPoint);
            var peer = netManager.Connect(
                targetEndPoint,
                new ConnectionToken(
                    ControllerId,
                    connectionToken.InstanceId,
                    localPeerCredential));
            if (peer != null)
            {
                pendingPeerControllers[peer] = connectionToken.ControllerId;
                peerCredentials[peer] = connectionToken.PeerCredential;
                LogPeerState(peer, "pending-connect");
            }
        }
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        // Reason distinguishes a real graceful leave (RemoteConnectionClose) from a transient
        // timeout/NAT drop (Timeout/ConnectionFailed). A one-sided timeout is the suspected rejoin
        // failure: we drop the peer but it never saw us drop, so it never re-announces its join info.
        Logger.Information("[LocationSync] OnPeerDisconnected from {peer}: reason={Reason}, socketError={SocketError}",
            peer, disconnectInfo.Reason, disconnectInfo.SocketErrorCode);

        string controllerId = null;
        ulong remoteSteamId = 0;
        bool hasRemainingSteamRoute = false;
        lock (peerGate)
        {
            peerSteamIds.TryGetValue(peer, out remoteSteamId);
            HoldUnconfirmedUpdates(peer);
            RemovePeerTracking(peer, out controllerId);

            if (controllerId != null)
            {
                if (remoteSteamId == 0)
                {
                    controllerSteamIds.TryGetValue(controllerId, out remoteSteamId);
                }
                if (remoteSteamId != 0)
                {
                    hasRemainingSteamRoute = HasTrackedPeer(controllerId, remoteSteamId);
                }
            }
        }

        FinishReceivedStreams(peer);

        if (controllerId != null)
        {
            missionContext.RemovePeer(peer);
            reliableMessageBatcher.Flush(controllerId, SendReliableMessagePayload);
            if (remoteSteamId != 0 && !hasRemainingSteamRoute)
            {
                steamBridge.Disconnect(remoteSteamId);
            }
        }
    }

    private void FinishReceivedStreams(NetPeer peer)
    {
        Guid? handoffStreamId = null;
        ReceivedDirectStream[] disconnectedStreams;
        lock (peerGate)
        {
            disconnectedStreams = receivedDirectStreams.Values
                .Where(stream => ReferenceEquals(stream.Peer, peer))
                .ToArray();

            if (pendingReliablePayloads.TryGetValue(peer, out var pending) &&
                pending.DrainOwner == ReliablePayloadDrainOwner.DirectPoller &&
                pending.Payloads.Count > 0)
            {
                ReceivedDirectStream direct = disconnectedStreams
                    .FirstOrDefault(stream => stream.RelayMarkerReceived);
                if (direct != null)
                {
                    pending.WaitingStream = direct;
                    handoffStreamId = direct.Id;
                }
            }
        }

        // The socket is gone and the regular drain skips unmapped peers, so release the rest here by stream id.
        if (handoffStreamId.HasValue)
            DrainReliablePayloads(peer, handoffStreamId);

        lock (peerGate)
        {
            foreach (ReceivedDirectStream stream in disconnectedStreams)
                stream.Close();
        }
    }

    public void OnNetworkError(IPEndPoint endPoint, SocketError socketError)
    {
        Logger.Error("Network error {socketError} sending to {endpoint}", socketError, endPoint);
    }

    public void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {

    }

    public void OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {

    }

    internal enum RouteCheck
    {
        Confirmed,
        AwaitingMembership,
        Rejected,
    }

    // An authenticated Steam socket can arrive before the campaign announces its credential.
    internal static RouteCheck CheckRoute(Guid credential, ulong steamId, Guid announcedCredential, ulong announcedSteamId)
    {
        if (announcedSteamId != 0 && steamId != announcedSteamId) return RouteCheck.Rejected;
        if (announcedCredential == Guid.Empty) return RouteCheck.AwaitingMembership;
        if (credential == announcedCredential) return RouteCheck.Confirmed;
        return steamId != 0 ? RouteCheck.AwaitingMembership : RouteCheck.Rejected;
    }

    public void OnConnectionRequest(ConnectionRequest request)
    {
        string token;
        try
        {
            token = request.Data.GetString(ConnectionToken.MaxSerializedLength);
        }
        catch (Exception)
        {
            request.Reject();
            return;
        }

        if (ConnectionToken.TryParse(token, out var connectionToken) == false)
        {
            request.Reject();
            return;
        }

        if (connectionToken.PeerCredential == Guid.Empty)
        {
            request.Reject();
            return;
        }

        if (!steamBridge.TryGetRemoteSteamId(request.RemoteEndPoint, out var steamId)) steamId = 0;

        lock (peerGate)
        {
            controllerSteamIds.TryGetValue(connectionToken.ControllerId, out var expectedSteamId);
            controllerPeerCredentials.TryGetValue(connectionToken.ControllerId, out var expectedCredential);
            var route = CheckRoute(connectionToken.PeerCredential, steamId, expectedCredential, expectedSteamId);
            if (instanceId == connectionToken.InstanceId && route != RouteCheck.Rejected &&
                !HasTrackedPeer(connectionToken.ControllerId, connectionToken.PeerCredential))
            {
                var peer = request.Accept();
                if (peer != null)
                {
                    pendingPeerControllers[peer] = connectionToken.ControllerId;
                    if (steamId != 0) peerSteamIds[peer] = steamId;
                    peerCredentials[peer] = connectionToken.PeerCredential;
                    LogPeerState(peer, "accepted-pending");
                }
                return;
            }
        }

        Logger.Warning("Rejected a mission peer with a different instance, credential, or Steam identity");
        request.Reject();
    }

    public void OnPeerConnected(NetPeer peer)
    {
        bool rejectPeer = false;
        string controllerIdToPromote = null;
        lock (peerGate)
        {
            if (pendingPeerControllers.TryGetValue(peer, out var controllerId))
            {
                controllerSteamIds.TryGetValue(controllerId, out var expectedSteamId);
                peerSteamIds.TryGetValue(peer, out var actualSteamId);
                peerCredentials.TryGetValue(peer, out var actualCredential);
                controllerPeerCredentials.TryGetValue(controllerId, out var expectedCredential);
                switch (CheckRoute(actualCredential, actualSteamId, expectedCredential, expectedSteamId))
                {
                    case RouteCheck.AwaitingMembership:
                        connectedPendingPeers.Add(peer);
                        LogPeerState(peer, "awaiting-membership");
                        break;
                    case RouteCheck.Rejected:
                        RemovePeerTracking(peer, out _);
                        rejectPeer = true;
                        break;
                    case RouteCheck.Confirmed:
                        controllerIdToPromote = controllerId;
                        break;
                }
            }
        }

        bool mappedPeer = controllerIdToPromote != null &&
            PromotePeer(peer, controllerIdToPromote);
        if (rejectPeer) netManager.DisconnectPeer(peer);

        if (mappedPeer)
        {
            Logger.Information(
                "[LocationSync] Credential-matched P2P link established: remote={Remote} localPort={LocalPort}",
                peer,
                netManager.LocalPort);
        }
        else if (!rejectPeer)
        {
            Logger.Debug(
                "[LocationSync] P2P socket connected and is waiting for its server credential announcement: remote={Remote}",
                peer);
        }

        lock (peerGate)
        {
            // A connected socket does not prove mapping readiness or Steam's physical route.
            LogPeerState(peer, rejectPeer ? "connected-rejected" : "transport-connected");
        }
    }

    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        var entered = payload.What;
        if (entered.PeerCredential == Guid.Empty)
        {
            Logger.Warning(
                "Ignoring mission peer {ControllerId} in {InstanceId} without a server credential",
                entered.ControllerId,
                entered.InstanceId);
            return;
        }

        var invalidPeers = new List<NetPeer>();
        IPEndPoint deferredNatEndPoint;
        var peersToPromote = new List<NetPeer>();
        bool alreadyTracked;
        int generation;
        lock (peerGate)
        {
            if (entered.InstanceId != instanceId) return;
            generation = instanceGeneration;
            if (controllerPeerCredentials.TryGetValue(entered.ControllerId, out var previous) && previous != entered.PeerCredential)
            {
                ClearStreams(entered.ControllerId, previous);
            }
            controllerSteamIds[entered.ControllerId] = entered.SteamId;
            controllerPeerCredentials[entered.ControllerId] = entered.PeerCredential;
            Logger.Information("[ReceivePath] utc={Utc:O} instance={Instance} generation={Generation} localController={LocalController} membershipController={Controller} expectedSteamId={SteamId}",
                DateTime.UtcNow, instanceId, instanceGeneration, controllerIdProvider.ControllerId, entered.ControllerId, entered.SteamId);

            foreach (var pair in pendingPeerControllers
                .Where(pair => pair.Value == entered.ControllerId)
                .ToArray())
            {
                peerSteamIds.TryGetValue(pair.Key, out var actualSteamId);
                peerCredentials.TryGetValue(pair.Key, out var actualCredential);
                var route = CheckRoute(actualCredential, actualSteamId, entered.PeerCredential, entered.SteamId);
                if (route == RouteCheck.Confirmed)
                {
                    if (connectedPendingPeers.Contains(pair.Key)) peersToPromote.Add(pair.Key);
                    continue;
                }

                // An earlier announcement can arrive while the next visit's deployment is in flight.
                if (route == RouteCheck.AwaitingMembership && actualCredential != previous &&
                    pendingReliablePayloads.ContainsKey(pair.Key))
                    continue;

                RemovePeerTracking(pair.Key, out _);
                invalidPeers.Add(pair.Key);
            }

            foreach (var pair in mappedPeerControllers
                .Where(pair => pair.Value == entered.ControllerId)
                .ToArray())
            {
                peerSteamIds.TryGetValue(pair.Key, out var actualSteamId);
                peerCredentials.TryGetValue(pair.Key, out var actualCredential);
                if (CheckRoute(actualCredential, actualSteamId, entered.PeerCredential, entered.SteamId) == RouteCheck.Confirmed)
                    continue;

                missionContext.RemovePeer(pair.Key);
                RemovePeerTracking(pair.Key, out _);
                invalidPeers.Add(pair.Key);
            }

            deferredNatIntroductions.TryGetValue(
                (entered.ControllerId, entered.PeerCredential),
                out deferredNatEndPoint);
            alreadyTracked = HasTrackedPeer(entered.ControllerId);
        }

        foreach (var peerToPromote in peersToPromote) PromotePeer(peerToPromote, entered.ControllerId);
        ConfirmBufferedUpdates(entered, generation);
        foreach (var invalidPeer in invalidPeers) netManager.DisconnectPeer(invalidPeer);
        if (alreadyTracked) return;

        Guid ownCredential;
        lock (peerGate)
        {
            ownCredential = localPeerCredential;
        }
        if (ownCredential == Guid.Empty) return;

        if (deferredNatEndPoint != null && entered.SteamId == 0)
        {
            lock (peerGate)
            {
                if (generation != instanceGeneration ||
                    entered.InstanceId != instanceId ||
                    HasTrackedPeer(entered.ControllerId))
                {
                    return;
                }

                Logger.Information("Connecting P2P: {TargetEndPoint}", deferredNatEndPoint);
                var peer = netManager.Connect(
                    deferredNatEndPoint,
                    new ConnectionToken(
                        ControllerId,
                        entered.InstanceId,
                        localPeerCredential));
                if (peer != null)
                {
                    deferredNatIntroductions.Remove(
                        (entered.ControllerId, entered.PeerCredential));
                    pendingPeerControllers[peer] = entered.ControllerId;
                    peerCredentials[peer] = entered.PeerCredential;
                }
            }
            return;
        }

        // A zero Steam id is a valid server announcement for direct campaign peers. The credential
        // still authenticates any inbound/NAT socket; Steam is needed only to initiate a Steam link.
        if (entered.SteamId == 0) return;
        if (!steamBridge.TryConnect(entered.SteamId, out var endpoint)) return;

        var token = new ConnectionToken(ControllerId, entered.InstanceId, ownCredential);
        bool redundantConnection;
        lock (peerGate)
        {
            redundantConnection = generation != instanceGeneration
                || entered.InstanceId != instanceId
                || HasTrackedPeer(entered.ControllerId);
            if (!redundantConnection)
            {
                var peer = netManager.Connect(endpoint, token);
                if (peer != null)
                {
                    pendingPeerControllers[peer] = entered.ControllerId;
                    peerSteamIds[peer] = entered.SteamId;
                    peerCredentials[peer] = entered.PeerCredential;
                    LogPeerState(peer, "steam-pending-connect");
                }
            }
        }

        if (redundantConnection) steamBridge.Disconnect(entered.SteamId);
    }

    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload)
    {
        HandlePeerDeparture(payload.What.ControllerId, payload.What.InstanceId);
    }

    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload)
    {
        HandlePeerDeparture(payload.What.ControllerId, payload.What.InstanceId);
    }

    private void HandlePeerDeparture(string controllerId, string departedInstanceId)
    {
        List<(NetPeer Peer, bool Mapped)> trackedPeers;
        var remoteSteamIds = new HashSet<ulong>();
        lock (peerGate)
        {
            if (departedInstanceId != instanceId) return;

            if (controllerSteamIds.TryGetValue(controllerId, out ulong announcedSteamId))
            {
                controllerSteamIds.Remove(controllerId);
                if (announcedSteamId != 0) remoteSteamIds.Add(announcedSteamId);
            }
            foreach (var pair in peerSteamIds)
            {
                TryGetTrackedController(pair.Key, out string trackedControllerId);
                if (trackedControllerId == controllerId && pair.Value != 0) remoteSteamIds.Add(pair.Value);
            }
            controllerPeerCredentials.TryGetValue(controllerId, out var departedCredential);
            controllerPeerCredentials.Remove(controllerId);
            ClearStreams(controllerId, departedCredential);
            RemoveDeferredNatIntroductions(controllerId);
            trackedPeers = RemoveTrackedPeers(controllerId, departedCredential);
            // The returning socket can share the departing socket's Steam tunnel.
            remoteSteamIds.ExceptWith(peerSteamIds.Values);
            if (routeDiagnostics.TryGetValue(controllerId, out var diagnostics))
            {
                diagnostics.End("controller-departed");
                routeDiagnostics.Remove(controllerId);
            }
        }

        reliableMessageBatcher.Remove(controllerId);

        foreach (var (peer, mapped) in trackedPeers)
        {
            if (mapped) missionContext.RemovePeer(peer);
            netManager.DisconnectPeer(peer);
        }

        foreach (ulong remoteSteamId in remoteSteamIds)
        {
            steamBridge.Disconnect(remoteSteamId);
        }
    }

    private void Handle_SteamPeerDisconnected(ulong remoteSteamId)
    {
        var disconnectedControllers = new List<(
            string ControllerId,
            List<(NetPeer Peer, bool Mapped)> TrackedPeers)>();
        lock (peerGate)
        {
            var controllerIds = new HashSet<string>();
            foreach (var pair in peerSteamIds)
            {
                if (pair.Value != remoteSteamId) continue;
                HoldUnconfirmedUpdates(pair.Key);
                if (pendingPeerControllers.TryGetValue(pair.Key, out string controllerId) ||
                    mappedPeerControllers.TryGetValue(pair.Key, out controllerId))
                {
                    controllerIds.Add(controllerId);
                }
            }

            foreach (string controllerId in controllerIds)
            {
                disconnectedControllers.Add((controllerId, RemoveTrackedPeers(controllerId)));
            }
        }

        foreach (var (controllerId, trackedPeers) in disconnectedControllers)
        {
            foreach (var (peer, mapped) in trackedPeers)
            {
                if (mapped) missionContext.RemovePeer(peer);
            }
            reliableMessageBatcher.Flush(controllerId, SendReliableMessagePayload);
            foreach (var (peer, _) in trackedPeers) netManager.DisconnectPeer(peer);
        }
    }

    private bool HasTrackedPeer(string controllerId)
    {
        return pendingPeerControllers.ContainsValue(controllerId) ||
            mappedPeerControllers.ContainsValue(controllerId);
    }

    private bool TryGetTrackedController(NetPeer peer, out string controllerId)
    {
        if (pendingPeerControllers.TryGetValue(peer, out controllerId)) return true;
        return mappedPeerControllers.TryGetValue(peer, out controllerId);
    }

    private bool HasTrackedPeer(string controllerId, Guid peerCredential)
    {
        foreach (var pair in pendingPeerControllers)
        {
            if (pair.Value == controllerId &&
                peerCredentials.TryGetValue(pair.Key, out var trackedCredential) &&
                trackedCredential == peerCredential)
            {
                return true;
            }
        }

        foreach (var pair in mappedPeerControllers)
        {
            if (pair.Value == controllerId &&
                peerCredentials.TryGetValue(pair.Key, out var trackedCredential) &&
                trackedCredential == peerCredential)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasTrackedPeer(string controllerId, ulong remoteSteamId)
    {
        foreach (var pair in pendingPeerControllers)
        {
            if (pair.Value == controllerId &&
                peerSteamIds.TryGetValue(pair.Key, out var trackedSteamId) &&
                trackedSteamId == remoteSteamId)
            {
                return true;
            }
        }

        foreach (var pair in mappedPeerControllers)
        {
            if (pair.Value == controllerId &&
                peerSteamIds.TryGetValue(pair.Key, out var trackedSteamId) &&
                trackedSteamId == remoteSteamId)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNewerSteamVisit(ulong steamId, Guid credential, Guid? retiredCredential) =>
        steamId != 0 && retiredCredential.HasValue && credential != retiredCredential;

    private List<(NetPeer Peer, bool Mapped)> RemoveTrackedPeers(string controllerId, Guid? retiredCredential = null)
    {
        var peers = new List<(NetPeer Peer, bool Mapped)>();
        foreach (var pair in pendingPeerControllers.ToArray())
        {
            if (pair.Value != controllerId) continue;
            if (peerSteamIds.TryGetValue(pair.Key, out var steamId) &&
                IsNewerSteamVisit(steamId, peerCredentials[pair.Key], retiredCredential))
                continue;
            peers.Add((pair.Key, false));
            RemovePeerTracking(pair.Key, out _);
        }

        foreach (var pair in mappedPeerControllers.ToArray())
        {
            if (pair.Value != controllerId) continue;
            peers.Add((pair.Key, true));
            RemovePeerTracking(pair.Key, out _);
        }

        return peers;
    }

    private void RemoveDeferredNatIntroductions(string controllerId)
    {
        foreach (var key in deferredNatIntroductions.Keys
            .Where(key => key.ControllerId == controllerId)
            .ToArray())
        {
            deferredNatIntroductions.Remove(key);
        }
    }

    private bool PromotePeer(NetPeer peer, string controllerId)
    {
        bool promoted = false;
        // The batcher's destination lock keeps later ordered sends behind both copies of the marker.
        reliableMessageBatcher.FlushThen(
            controllerId,
            SendReliableMessagePayload,
            () =>
            {
                string relayInstanceId;
                lock (peerGate)
                {
                    if (!pendingPeerControllers.TryGetValue(peer, out string pendingControllerId) ||
                        pendingControllerId != controllerId || missionContext.IsUpdateStreamIncomplete(controllerId))
                    {
                        return;
                    }

                    HoldUnconfirmedUpdates(peer);
                    pendingPeerControllers.Remove(peer);
                    connectedPendingPeers.Remove(peer);
                    mappedPeerControllers[peer] = controllerId;
                    missionContext.MapPeer(controllerId, peer);
                    promoted = true;
                    LogPeerState(peer, "promoted");
                    relayInstanceId = instanceId;
                }

                StartDirectStream(peer, controllerId, relayInstanceId);
            });
        return promoted;
    }

    // A Steam replacement can also lose its socket before the new credential is announced.
    private void HoldUnconfirmedUpdates(NetPeer peer)
    {
        if (!connectedPendingPeers.Contains(peer) || !pendingReliablePayloads.TryGetValue(peer, out var pending)) return;

        // Once this socket's marker was accepted, even a fresh queue belongs to that stream.
        // FinishReceivedStreams drains it on disconnect. Otherwise only keep updates after the marker.
        if (receivedDirectStreams.Values.Any(stream => ReferenceEquals(stream.Peer, peer))) return;
        if (!pending.Payloads.Where(item => item.Method == DeliveryMethod.ReliableOrdered).Skip(1).Any()) return;

        peerSteamIds.TryGetValue(peer, out ulong steamId);
        pending.AwaitingMembership = (pendingPeerControllers[peer], peerCredentials[peer], steamId);
    }

    // The campaign poller owns these queues until it matches their markers, before it releases held relays.
    private void ConfirmBufferedUpdates(NetworkMissionPeerEntered entered, int generation)
    {
        var confirmed = new List<NetPeer>();
        lock (peerGate)
        {
            if (instanceGeneration != generation) return;
            foreach (var pair in pendingReliablePayloads.ToArray())
            {
                if (pair.Value.AwaitingMembership is not { } remote || remote.ControllerId != entered.ControllerId)
                    continue;

                var route = CheckRoute(remote.Credential, remote.SteamId, entered.PeerCredential, entered.SteamId);
                if (route == RouteCheck.Confirmed)
                    confirmed.Add(pair.Key);
                else if (route == RouteCheck.Rejected)
                {
                    Logger.Warning("Dropped {Count} buffered mission payload(s) from {ControllerId}: {Mismatch} did not match",
                        pair.Value.Payloads.Count, remote.ControllerId, remote.SteamId != entered.SteamId ? "Steam id" : "credential");
                    DropPendingPayloads(pair.Key, pair.Value);
                }
            }
        }

        foreach (var peer in confirmed) AcceptBufferedDirectStreamStart(peer);
    }

    private void StartDirectStream(NetPeer peer, string controllerId, string relayInstanceId)
    {
        // Each stream marker travels over both direct and relay routes. Ordered direct payloads wait
        // until the matching relay marker arrives, so a direct update cannot overtake an earlier relayed one.
        // Close a direct stream that a reconnect may have replaced before opening the new one.
        SendDirectStreamEnded(controllerId, relayInstanceId);
        var id = Guid.NewGuid();
        lock (peerGate) sentDirectStreams[controllerId] = (id, 0);
        var streamStart = serializer.Serialize(new NetworkMissionDirectStreamStarted(ControllerId, id));
        relayNetwork.SendAll(new RelayPacket(DeliveryMethod.ReliableOrdered, relayInstanceId, controllerId, streamStart));
        peer.Send(streamStart, DeliveryMethod.ReliableOrdered);
    }

    // Returns null when this stream was already accepted. Holds the queue only if its relay marker
    // hasn't arrived yet.
    private ReceivedDirectStream AcceptDirectStreamStarted(NetPeer peer, NetworkMissionDirectStreamStarted streamStart)
    {
        if (receivedDirectStreams.ContainsKey(streamStart.Id)) return null;

        var direct = new ReceivedDirectStream(
            peer,
            streamStart.ControllerId,
            streamStart.Id,
            GetTimestamp() + (long)(RelayMarkerTimeout.TotalSeconds * Stopwatch.Frequency));
        receivedDirectStreams[streamStart.Id] = direct;
        if (receivedRelayMarkers.Remove(streamStart.Id))
        {
            direct.RelayMarkerReceived = true;
            return direct;
        }

        if (!pendingReliablePayloads.TryGetValue(peer, out var waiting))
            pendingReliablePayloads[peer] = waiting = new PendingReliablePayloads();
        waiting.WaitingStream = direct;
        return direct;
    }

    // Drain here, on the campaign poller, before it can publish a later fallback relay.
    private void Handle_MissionDirectStreamStarted(MessagePayload<NetworkMissionDirectStreamStarted> payload)
    {
        var streamStart = payload.What;

        NetPeer peer;
        bool relayMarkerArrivedFirst = false;
        lock (peerGate)
        {
            peer = pendingReliablePayloads.FirstOrDefault(pair => pair.Value.WaitingStream?.Id == streamStart.Id).Key;
            if (peer == null)
            {
                relayMarkerArrivedFirst = true;
                receivedRelayMarkers[streamStart.Id] = streamStart.ControllerId;
                // An old route's marker must not admit a replacement socket before its credential matches.
                peer = pendingReliablePayloads.FirstOrDefault(pair =>
                    !pair.Value.Disconnected && !pair.Value.AwaitingMembership.HasValue &&
                    mappedPeerControllers.TryGetValue(pair.Key, out string mappedController) &&
                    mappedController == streamStart.ControllerId).Key;
                if (peer == null) return;
            }
            else
            {
                pendingReliablePayloads[peer].WaitingStream.RelayMarkerReceived = true;
            }
        }

        // A direct marker can still be buffered when the relay marker is released first.
        // Deserialize it outside peerGate so route invalidation is never blocked by a handler.
        if (relayMarkerArrivedFirst) AcceptBufferedDirectStreamStart(peer);
        else DrainReliablePayloads(peer, streamStart.Id);
    }

    private void AcceptBufferedDirectStreamStart(NetPeer peer)
    {
        byte[] markerData;
        PendingReliablePayloads pending;
        lock (peerGate)
        {
            if (!pendingReliablePayloads.TryGetValue(peer, out pending) || pending.WaitingStream != null) return;

            var first = pending.Payloads.FirstOrDefault(item => item.Method == DeliveryMethod.ReliableOrdered);
            if (first.Data == null) return;
            markerData = first.Data;
        }

        object marker = null;
        try
        {
            marker = serializer.Deserialize(markerData);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to read a buffered direct stream marker from {Peer}", peer);
        }

        ReceivedDirectStream direct;
        lock (peerGate)
        {
            if (!pendingReliablePayloads.TryGetValue(peer, out var current) || current != pending) return;
            pending.AwaitingMembership = null;
            if (marker is not NetworkMissionDirectStreamStarted streamStart)
            {
                if (pending.Disconnected) DropPendingPayloads(peer, pending);
                return;
            }

            // The marker stays queued, and draining it again does nothing because its id is already known.
            direct = AcceptDirectStreamStarted(peer, streamStart);
            if (direct == null) return;
            pending.WaitingStream = direct;
            if (pending.Disconnected) direct.Close();
            if (!direct.RelayMarkerReceived) return;
        }

        // The relay may have passed under an earlier membership, so there may be no later release.
        DrainReliablePayloads(peer, direct.Id);
    }

    private void Handle_MissionDirectStreamEnded(MessagePayload<NetworkMissionDirectStreamEnded> payload)
    {
        NetworkMissionDirectStreamEnded ended = payload.What;
        long expected = ended.PayloadCount;
        ReceivedDirectStream pendingDirect;
        bool hasRelayMarker;
        int generation;
        lock (peerGate)
        {
            if (instanceId == null) return;
            generation = instanceGeneration;
            receivedDirectStreams.TryGetValue(ended.Id, out pendingDirect);
            hasRelayMarker = pendingDirect?.RelayMarkerReceived == true;
        }

        // A later relayed update must not overtake direct ones still being handled, so hold this poller until they are published.
        // Without its relay marker the stream can't be released any more, so waiting wouldn't help.
        if (hasRelayMarker)
            pendingDirect.WaitForPublished(expected, StreamEndTimeout);

        List<NetPeer> failedPeers;
        lock (peerGate)
        {
            if (generation != instanceGeneration) return;

            // The stream may have been cleared while the poller waited above.
            receivedDirectStreams.TryGetValue(ended.Id, out var direct);
            bool relayMarkerWithoutStream = receivedRelayMarkers.ContainsKey(ended.Id);
            DirectStreamResult result = ReceivedDirectStream.EvaluateDirectStream(
                ended,
                direct,
                relayMarkerWithoutStream);
            if (result == DirectStreamResult.Complete)
            {
                receivedDirectStreams.Remove(ended.Id);
                return;
            }

            if (result == DirectStreamResult.NothingSent)
            {
                // Nothing was sent directly, so a direct marker that never arrived loses no updates.
                receivedRelayMarkers.Remove(ended.Id);
                return;
            }

            string published = direct != null
                ? direct.Published.ToString()
                : "no direct stream";
            bool streamRelayMarkerReceived = direct?.RelayMarkerReceived == true;
            failedPeers = FailUpdateStream(
                ended.ControllerId,
                $"direct stream end {ended.Id} expected {expected} payload(s), published {published}, relay marker received {streamRelayMarkerReceived}");
        }

        foreach (NetPeer peer in failedPeers) netManager.DisconnectPeer(peer);
    }


    private void ClearReceivedStreams(string controllerId, Guid? retiredCredential = null)
    {
        var streamPeers = new HashSet<NetPeer>(ReferenceComparer<NetPeer>.Instance);
        foreach (var pair in receivedDirectStreams
            .Where(pair => pair.Value.ControllerId == controllerId)
            .ToArray())
        {
            streamPeers.Add(pair.Value.Peer);
            pair.Value.Close();
            receivedDirectStreams.Remove(pair.Key);
        }

        foreach (Guid id in receivedRelayMarkers
            .Where(pair => pair.Value == controllerId)
            .Select(pair => pair.Key)
            .ToArray())
        {
            receivedRelayMarkers.Remove(id);
        }

        foreach (var pair in pendingReliablePayloads.ToArray())
        {
            // A replacement can arrive before several queued entries. Only retire the old visit here.
            if (pair.Value.AwaitingMembership is { } remote && remote.ControllerId == controllerId &&
                IsNewerSteamVisit(remote.SteamId, remote.Credential, retiredCredential))
                continue;

            if (pair.Value.AwaitingMembership?.ControllerId == controllerId ||
                pair.Value.WaitingStream?.ControllerId == controllerId ||
                streamPeers.Contains(pair.Key) ||
                (mappedPeerControllers.TryGetValue(pair.Key, out var mappedController) &&
                    mappedController == controllerId))
            {
                DropPendingPayloads(pair.Key, pair.Value);
            }
        }
    }

    private void ClearStreams(string controllerId, Guid retiredCredential)
    {
        sentDirectStreams.Remove(controllerId);
        ClearReceivedStreams(controllerId, retiredCredential);
    }

    // Caller holds peerGate. Both receive paths stop admitting updates for this sender for the rest of this visit.
    private List<NetPeer> FailUpdateStream(string controllerId, string reason)
    {
        Logger.Warning(
            "Stopped applying mission updates from {ControllerId}, leaving the mission: {Reason}",
            controllerId,
            reason);
        missionContext.MarkUpdateStreamIncomplete(controllerId);
        ClearReceivedStreams(controllerId);
        return RemoveTrackedPeers(controllerId).Select(pair => pair.Peer).ToList();
    }

    private void RemovePeerTracking(NetPeer peer, out string controllerId)
    {
        TryGetTrackedController(peer, out controllerId);

        LogPeerState(peer, "removing");
        if (receiveDiagnostics.TryGetValue(peer, out var diagnostics))
        {
            diagnostics.End("peer-removed");
            receiveDiagnostics.Remove(peer);
        }
        pendingPeerControllers.Remove(peer);
        mappedPeerControllers.Remove(peer);
        peerSteamIds.Remove(peer);
        peerCredentials.Remove(peer);
        connectedPendingPeers.Remove(peer);
        // A transport timeout does not revoke mission membership or the ordered payloads already accepted.
        if (pendingReliablePayloads.TryGetValue(peer, out var pending))
        {
            pending.Disconnected = true;
            bool hasReceivedStream = receivedDirectStreams.Values
                .Any(stream => ReferenceEquals(stream.Peer, peer));
            bool holdsAcceptedPayloads = pending.AwaitingMembership.HasValue || pending.WaitingStream != null ||
                (hasReceivedStream && pending.Payloads.Count > 0);
            if (!holdsAcceptedPayloads) DropPendingPayloads(peer, pending);
        }
    }

    private void DropPendingPayloads(NetPeer peer, PendingReliablePayloads pending)
    {
        pendingReliableBytes -= pending.Bytes;
        pendingReliablePayloadCount -= pending.Payloads.Count;
        pendingReliablePayloads.Remove(peer);
    }

    private void ResetReliableStreams()
    {
        foreach (ReceivedDirectStream stream in receivedDirectStreams.Values)
        {
            stream.Close();
        }

        sentDirectStreams.Clear();
        receivedRelayMarkers.Clear();
        receivedDirectStreams.Clear();
        pendingReliablePayloads.Clear();
        pendingReliableBytes = 0;
        pendingReliablePayloadCount = 0;
    }

    private bool TryBufferReliablePayload(NetPeer peer, NetPacketReader reader, DeliveryMethod method)
    {
        pendingReliablePayloads.TryGetValue(peer, out var pending);
        int bytes = reader.AvailableBytes;
        if (bytes > MaxPendingReliableBytesPerPeer - (pending?.Bytes ?? 0) ||
            bytes > 4 * MaxPendingReliableBytesPerPeer - pendingReliableBytes ||
            (pending?.Payloads.Count ?? 0) >= MaxPendingReliablePayloadsPerPeer ||
            pendingReliablePayloadCount >= 4 * MaxPendingReliablePayloadsPerPeer)
        {
            return false;
        }

        if (pending == null)
        {
            pending = new PendingReliablePayloads();
            pendingReliablePayloads.Add(peer, pending);
        }
        pending.Payloads.Enqueue((reader.GetRemainingBytes(), method));
        pending.Bytes += bytes;
        pendingReliableBytes += bytes;
        pendingReliablePayloadCount++;
        return true;
    }

    private void FailOverdueRelayMarkers()
    {
        var failedPeers = new List<NetPeer>();
        lock (peerGate)
        {
            foreach (NetPeer peer in pendingReliablePayloads.Keys.ToArray())
            {
                if (!pendingReliablePayloads.TryGetValue(peer, out var pending) ||
                    pending.DrainOwner != ReliablePayloadDrainOwner.AwaitingRelay)
                    continue;
                ReceivedDirectStream stream = pending.WaitingStream;
                if (GetTimestamp() < stream.RelayDeadline) continue;

                failedPeers.AddRange(FailUpdateStream(
                    stream.ControllerId,
                    $"direct stream {stream.Id} did not receive its relay marker before the deadline"));
            }
        }

        foreach (NetPeer failedPeer in failedPeers)
            netManager.DisconnectPeer(failedPeer);
    }

    private void DrainPendingReliablePayloads()
    {
        NetPeer[] peers;
        lock (peerGate) peers = pendingReliablePayloads.Keys.ToArray();

        foreach (NetPeer peer in peers)
            DrainReliablePayloads(peer, streamId: null);
    }

    private bool CanDrain(NetPeer peer, PendingReliablePayloads pending, Guid? streamId)
    {
        if (streamId.HasValue)
        {
            return pending.DrainOwner == ReliablePayloadDrainOwner.RelayReleased &&
                pending.WaitingStream.Id == streamId;
        }

        // A null id is the direct poller's regular pass, which only drains a still-mapped peer.
        return pending.DrainOwner == ReliablePayloadDrainOwner.DirectPoller &&
            mappedPeerControllers.ContainsKey(peer);
    }

    // The owner is fixed under peerGate before either poller starts draining a held queue.
    private void DrainReliablePayloads(NetPeer peer, Guid? streamId)
    {
        while (true)
        {
            (byte[] Data, DeliveryMethod Method) payload;
            int generation;
            lock (peerGate)
            {
                if (!pendingReliablePayloads.TryGetValue(peer, out var pending)) return;
                if (!CanDrain(peer, pending, streamId)) return;

                if (pending.Payloads.Count == 0)
                {
                    pendingReliablePayloads.Remove(peer);
                    return;
                }

                generation = instanceGeneration;
                payload = pending.Payloads.Dequeue();
                pending.Bytes -= payload.Data.Length;
                pendingReliableBytes -= payload.Data.Length;
                pendingReliablePayloadCount--;
                if (receiveDiagnostics.TryGetValue(peer, out var diagnostics))
                    diagnostics.Record(ReceivePathEvent.MappedReceive, payload.Data.Length);
                if (battleBenchmark?.IsRecording == true && mappedPeerControllers.TryGetValue(peer, out string sender))
                    battleBenchmark.RecordReceived(sender, reliable: true, payload.Data.Length);
            }
            try
            {
                HandleReceivedPayload(peer, payload.Data, generation, streamId, payload.Method);
            }
            catch (Exception ex)
            {
                // A payload that fails to deserialize or whose packet handler throws must not strand the release.
                Logger.Error(
                    ex,
                    "Failed to process a buffered mission payload from {Peer} (stream {StreamId})",
                    peer,
                    streamId);
            }
        }
    }

#if DEBUG
    internal bool TryGetPeerRouteState(
        string controllerId,
        out bool credentialAnnounced,
        out bool routeExists,
        out bool credentialMatched,
        out bool steamIdentityMatched,
        out bool mapped)
    {
        credentialAnnounced = false;
        routeExists = false;
        credentialMatched = false;
        steamIdentityMatched = false;
        mapped = false;

        if (string.IsNullOrEmpty(controllerId)) return false;

        lock (peerGate)
        {
            credentialAnnounced = controllerPeerCredentials.TryGetValue(
                controllerId,
                out Guid expectedCredential);
            controllerSteamIds.TryGetValue(controllerId, out ulong expectedSteamId);

            NetPeer peer = mappedPeerControllers
                .FirstOrDefault(pair => pair.Value == controllerId)
                .Key;
            mapped = peer != null;
            if (peer == null)
            {
                peer = pendingPeerControllers
                    .FirstOrDefault(pair => pair.Value == controllerId)
                    .Key;
            }

            routeExists = peer != null;
            if (peer != null)
            {
                credentialMatched = credentialAnnounced &&
                    peerCredentials.TryGetValue(peer, out Guid presentedCredential) &&
                    presentedCredential == expectedCredential;
                peerSteamIds.TryGetValue(peer, out ulong actualSteamId);
                steamIdentityMatched = expectedSteamId == 0 || actualSteamId == expectedSteamId;
            }

            return credentialAnnounced || routeExists;
        }
    }
#endif

    // Called under peerGate, including receive callbacks, so no per-packet context allocation.
    private IReceivePathDiagnostics GetReceiveDiagnostics(NetPeer peer)
    {
        if (!receiveDiagnostics.TryGetValue(peer, out var diagnostics))
        {
            TryGetTrackedController(peer, out var controller);
            diagnostics = diagnosticsFactory();
            diagnostics.Start(Logger, $"mission-receive instance={instanceId} generation={instanceGeneration} " +
                $"localController={controllerIdProvider.ControllerId} remoteController={controller} " +
                $"peer={peer} peerId={peer.Id} localPort={netManager.LocalPort}");
            receiveDiagnostics[peer] = diagnostics;
        }
        return diagnostics;
    }

    // The batched messages already counted their own bytes when sent; this adds the envelope's framing.
    private void RecordAggregateSent(AggregateMessagePacket packet, int framingOverhead)
    {
        battleBenchmark?.RecordTypeSent(typeof(AggregateMessagePacket), framingOverhead);
    }

    private void RecordRoute(string controllerId, ReceivePathEvent route, int bytes)
    {
        lock (peerGate)
        {
            if (!routeDiagnostics.TryGetValue(controllerId, out var diagnostics))
            {
                diagnostics = diagnosticsFactory();
                diagnostics.Start(Logger, $"mission-send-attempt instance={instanceId} generation={instanceGeneration} " +
                    $"localController={controllerIdProvider.ControllerId} remoteController={controllerId}");
                routeDiagnostics[controllerId] = diagnostics;
            }
            diagnostics.Record(route, bytes);
        }
    }

    private void LogPeerState(NetPeer peer, string transition)
    {
        pendingPeerControllers.TryGetValue(peer, out var pendingController);
        mappedPeerControllers.TryGetValue(peer, out var mappedController);
        string controller = mappedController ?? pendingController;
        if (controller != null) GetReceiveDiagnostics(peer);
        ulong expectedSteamId = 0;
        if (controller != null) controllerSteamIds.TryGetValue(controller, out expectedSteamId);
        peerSteamIds.TryGetValue(peer, out var actualSteamId);
        bool contextMapped = controller != null && missionContext.TryGetPeer(controller, out var contextPeer)
            && ReferenceEquals(peer, contextPeer);
        Logger.Information("[ReceivePath] utc={Utc:O} instance={Instance} generation={Generation} localController={LocalController} " +
            "transition={Transition} peer={Peer} peerId={PeerId} localPort={LocalPort} pendingController={PendingController} " +
            "mappedController={MappedController} contextMapped={ContextMapped} awaitingMembership={AwaitingMembership} " +
            "expectedSteamId={ExpectedSteamId} trackedSteamId={ActualSteamId}",
            DateTime.UtcNow, instanceId, instanceGeneration, controllerIdProvider.ControllerId, transition,
            peer, peer.Id, netManager.LocalPort, pendingController, mappedController, contextMapped,
            connectedPendingPeers.Contains(peer), expectedSteamId, actualSteamId);
    }

    private void EndDiagnostics(string reason)
    {
        foreach (var diagnostics in receiveDiagnostics.Values) diagnostics.End(reason);
        foreach (var diagnostics in routeDiagnostics.Values) diagnostics.End(reason);
        receiveDiagnostics.Clear();
        routeDiagnostics.Clear();
    }

    public void SendAll(IMessage message)
    {
        IReadOnlyCollection<string> controllers = missionContext.ControllersInMission;
        if (controllers.Count == 0) return;

        // The payload has nothing per peer, so every controller's batcher gets the same bytes.
        MessagePacket packet = MessagePacket.Create(message, serializer);
        foreach (var controllerId in controllers)
        {
            SendMessagePacket(controllerId, packet);
        }
    }

    public void SendAll(IPacket packet)
    {
        SendAll(packet, movementPacketCompressor.Serialize(packet));
    }

    public void SendAll(IPacket packet, byte[] serializedPacket)
    {
        foreach (var controllerId in missionContext.ControllersInMission)
        {
            Send(controllerId, packet, serializedPacket);
        }
    }

    public void Send(string controllerId, IMessage message)
    {
        SendMessagePacket(controllerId, MessagePacket.Create(message, serializer));
    }

    public void SendAllBut(string excludedId, IMessage message)
    {
        MessagePacket packet = MessagePacket.Create(message, serializer);
        foreach (var controllerId in missionContext.ControllersInMission.Where(id => id != excludedId))
        {
            SendMessagePacket(controllerId, packet);
        }
    }

    public void SendAllBut(string excludedId, IPacket packet)
    {
        byte[] data = movementPacketCompressor.Serialize(packet);
        foreach (var controllerId in missionContext.ControllersInMission.Where(id => id != excludedId))
        {
            Send(controllerId, packet, data);
        }
    }

    public void Send(string controllerId, IPacket packet)
    {
        Send(controllerId, packet, movementPacketCompressor.Serialize(packet));
    }

    public void Send(string controllerId, IPacket packet, byte[] data)
    {
        if (packet is MessagePacket messagePacket)
        {
            SendMessagePacket(controllerId, messagePacket);
            return;
        }

        if (packet.DeliveryMethod.IsReliableStream())
        {
            battleBenchmark?.RecordReliableMessageSent(controllerId, data.Length);
            reliableMessageBatcher.FlushThen(
                controllerId,
                SendReliableMessagePayload,
                () => SendPacketToController(controllerId, packet, data));
            return;
        }

        SendPacketToController(controllerId, packet, data);
    }

    private void SendMessagePacket(string controllerId, MessagePacket messagePacket)
    {
        battleBenchmark?.RecordReliableMessageSent(controllerId, messagePacket.Data.Length);
        battleBenchmark?.RecordTypeSent(messagePacket.MessageType, messagePacket.Data.Length);
        // Spawn admission must see a bare message before later authority changes reach the game thread.
        if (messagePacket.MessageType == typeof(NetworkSpawnBattleAgents))
        {
            reliableMessageBatcher.SendImmediate(
                controllerId,
                messagePacket.Data,
                SendReliableMessagePayload);
            return;
        }

        reliableMessageBatcher.Send(
            controllerId,
            messagePacket.Data,
            GetMaxReliablePayloadBytes(controllerId),
            SendReliableMessagePayload);
    }

    private void SendPacketToController(string controllerId, IPacket packet, byte[] data)
    {
        if (missionContext.TryGetPeer(controllerId, out NetPeer peer))
        {
            RecordRoute(controllerId, ReceivePathEvent.MissionPeerSend, data.Length);
            DeliveryMethod? sent = SendDirectPayload(controllerId, peer, packet, data);
            if (sent.HasValue && battleBenchmark?.IsRecording == true)
            {
                battleBenchmark.RecordTypeSent(packet.GetType(), data.Length);
                battleBenchmark.RecordSent(controllerId, sent.Value.IsReliable(), data.Length,
                    peer.GetMaxSinglePacketSize(sent.Value), relayed: false);
            }
            return;
        }

        string relayInstanceId;
        lock (peerGate) relayInstanceId = instanceId;

        if (IsMovementPacket(packet))
        {
            int maxRelayPayloadBytes = GetMaxRelayPayloadBytes(relayInstanceId, controllerId);
            if (data.Length > maxRelayPayloadBytes)
            {
                if (maxRelayPayloadBytes > 0)
                {
                    Logger.Warning(
                        "[BattleTraffic] Discarding oversized {PacketType} relay payload for {ControllerId}: " +
                        "{PayloadBytes} bytes, budget={BudgetBytes}",
                        packet.PacketType,
                        controllerId,
                        data.Length,
                        maxRelayPayloadBytes);
                }
                return;
            }
        }

        battleBenchmark?.RecordTypeSent(packet.GetType(), data.Length);
        SendRelayedPayload(controllerId, relayInstanceId, packet.DeliveryMethod, data);
    }

    private void SendReliableMessagePayload(string controllerId, byte[] data)
    {
        if (missionContext.TryGetPeer(controllerId, out NetPeer peer))
        {
            RecordRoute(controllerId, ReceivePathEvent.MissionPeerSend, data.Length);
            if (battleBenchmark?.IsRecording == true)
                battleBenchmark.RecordSent(controllerId, reliable: true, data.Length,
                    peer.GetMaxSinglePacketSize(DeliveryMethod.ReliableOrdered), relayed: false);
            SendDirectPayload(controllerId, peer, data);
            return;
        }

        string relayInstanceId;
        lock (peerGate) relayInstanceId = instanceId;
        SendRelayedPayload(controllerId, relayInstanceId, DeliveryMethod.ReliableOrdered, data);
    }

    // Ordered sends must run inside the batcher's destination lock, so the end message can't miss one
    // that was just sent.
    private void CountDirectSend(string controllerId)
    {
        lock (peerGate)
        {
            if (sentDirectStreams.TryGetValue(controllerId, out var stream))
                sentDirectStreams[controllerId] = (stream.Id, stream.Count + 1);
        }
    }

    private DeliveryMethod? SendDirectPayload(string controllerId, NetPeer peer, IPacket packet, byte[] data)
    {
        DeliveryMethod? sent = Send(peer, packet, data);
        if (sent == DeliveryMethod.ReliableOrdered) CountDirectSend(controllerId);
        return sent;
    }

    private void SendDirectPayload(string controllerId, NetPeer peer, byte[] data)
    {
        peer.Send(data, DeliveryMethod.ReliableOrdered);
        CountDirectSend(controllerId);
    }

    private void SendRelayedPayload(string controllerId, string relayInstanceId, DeliveryMethod method, byte[] data)
    {
        if (method == DeliveryMethod.ReliableOrdered)
        {
            SendDirectStreamEnded(controllerId, relayInstanceId);
        }
        RecordRoute(controllerId, ReceivePathEvent.CampaignRelaySend, data.Length);
        relayNetwork.SendAll(new RelayPacket(method, relayInstanceId, controllerId, data));
    }

    private void SendDirectStreamEnded(string controllerId, string relayInstanceId)
    {
        (Guid Id, long Count) stream;
        lock (peerGate)
        {
            if (!sentDirectStreams.TryGetValue(controllerId, out stream)) return;
            sentDirectStreams.Remove(controllerId);
        }

        var data = serializer.Serialize(new NetworkMissionDirectStreamEnded(ControllerId, stream.Id, stream.Count));
        relayNetwork.SendAll(new RelayPacket(DeliveryMethod.ReliableOrdered, relayInstanceId, controllerId, data));
    }

    // Largest reliable payload that leaves as one datagram on the controller's current route, so batches don't fragment.
    private int GetMaxReliablePayloadBytes(string controllerId)
    {
        if (missionContext.TryGetPeer(controllerId, out NetPeer peer))
            return peer.GetMaxSinglePacketSize(DeliveryMethod.ReliableOrdered);

        string currentInstanceId;
        lock (peerGate)
        {
            currentInstanceId = instanceId;
        }

        return GetMaxRelayPayloadBytes(currentInstanceId, controllerId);
    }

    private bool IsControllerConnected(string controllerId)
    {
        return missionContext.ControllersInMission.Contains(controllerId);
    }

    // Peer-reported MTUs can be optimistic, so cap nonfragmentable sends at a conservative ceiling.
    internal const int SafeSinglePacketBytes = 1000;

    public int GetMaxUnreliablePayloadBytes(string controllerId)
    {
        if (string.IsNullOrEmpty(controllerId)) return 0;

        if (missionContext.TryGetPeer(controllerId, out NetPeer peer))
        {
            return Math.Min(
                SafeSinglePacketBytes,
                Math.Max(0, peer.GetMaxSinglePacketSize(DeliveryMethod.Unreliable)));
        }

        string currentInstanceId;
        lock (peerGate)
        {
            currentInstanceId = instanceId;
        }

        return Math.Min(
            SafeSinglePacketBytes,
            Math.Max(0, GetMaxRelayPayloadBytes(currentInstanceId, controllerId)));
    }

    public int GetMaxUnreliablePayloadBytes()
    {
        int maxPayloadBytes = SafeSinglePacketBytes;
        bool hasRoute = false;
        bool hasViableRoute = false;

        foreach (string controllerId in missionContext.ControllersInMission)
        {
            hasRoute = true;
            int routePayloadBytes = GetMaxUnreliablePayloadBytes(controllerId);

            if (routePayloadBytes <= 0) continue;

            hasViableRoute = true;
            maxPayloadBytes = Math.Min(maxPayloadBytes, routePayloadBytes);
        }

        return hasRoute && !hasViableRoute ? 0 : maxPayloadBytes;
    }

    // Steam's counters win over LiteNetLib's ping on a bridged peer, because Steam drops pings in its unreliable lane.
    public bool TryGetRouteHealth(string controllerId, out RouteHealth health)
    {
#if DEBUG
        if (TryGetSimulatedRouteHealth(controllerId, out health)) return true;
#endif
        health = default;
        if (!missionContext.TryGetPeer(controllerId, out NetPeer peer)) return false;

        // LiteNetLib holds reliable packets behind its window, so this backlog never shows in Steam's counters.
        long queuedBytes = (long)(peer.GetPacketsCountInReliableQueue(0, true) +
            peer.GetPacketsCountInReliableQueue(0, false)) * SafeSinglePacketBytes;

        ulong remoteSteamId;
        lock (peerGate)
        {
            peerSteamIds.TryGetValue(peer, out remoteSteamId);
        }

        if (remoteSteamId != 0 && steamBridge.TryGetRouteHealth(remoteSteamId, out RouteHealth steamHealth))
        {
            health = new RouteHealth(
                steamHealth.RoundTripMilliseconds,
                steamHealth.Quality,
                steamHealth.QueuedBytes + queuedBytes);
            return true;
        }

        health = new RouteHealth(peer.RoundTripTime, RouteHealth.UnknownQuality, queuedBytes);
        return true;
    }

#if DEBUG
    private readonly Dictionary<string, (int RoundTripMilliseconds, long ExpiresAt)> simulatedRouteRoundTrips = new();

    /// <summary>Makes a route report the given RTT for a while, so back-off can be driven without a shaped link.</summary>
    internal void SetSimulatedRouteRoundTrip(string controllerId, float durationSeconds, int roundTripMilliseconds)
    {
        lock (peerGate)
        {
            simulatedRouteRoundTrips[controllerId] = (
                roundTripMilliseconds,
                Stopwatch.GetTimestamp() + (long)(durationSeconds * Stopwatch.Frequency));
        }
    }

    /// <summary>Returns a route's unexpired simulated reading, dropping it once it has run out.</summary>
    private bool TryGetSimulatedRouteHealth(string controllerId, out RouteHealth health)
    {
        health = default;
        lock (peerGate)
        {
            if (!simulatedRouteRoundTrips.TryGetValue(controllerId, out var simulated)) return false;
            if (Stopwatch.GetTimestamp() >= simulated.ExpiresAt)
            {
                simulatedRouteRoundTrips.Remove(controllerId);
                return false;
            }

            health = new RouteHealth(simulated.RoundTripMilliseconds, RouteHealth.UnknownQuality, 0);
            return true;
        }
    }
#endif

    // Caches this route's relay payload budget, which this client's own controller id bounds on the server's return leg.
    private int GetMaxRelayPayloadBytes(string currentInstanceId, string targetControllerId)
    {
        var key = (currentInstanceId, targetControllerId);
        lock (relayPayloadBudgetGate)
        {
            if (!relayPayloadBudgets.TryGetValue(key, out int payloadBytes))
            {
                payloadBytes = CalculateMaxRelayPayloadBytes(
                    serializer, currentInstanceId, targetControllerId, ControllerId, SafeSinglePacketBytes);
                relayPayloadBudgets[key] = payloadBytes;
                if (payloadBytes <= 0)
                {
                    Logger.Warning(
                        "[BattleTraffic] Relay framing leaves no unreliable payload capacity for " +
                        "{ControllerId} in {InstanceId}",
                        targetControllerId,
                        currentInstanceId);
                }
            }

            return payloadBytes;
        }
    }

    // Largest payload whose relay envelope fits one datagram both ways: naming the target on the way to the server, and the
    // source on the way back.
    internal static int CalculateMaxRelayPayloadBytes(
        ICommonSerializer serializer,
        string instanceId,
        string targetControllerId,
        string sourceControllerId,
        int maxDatagramBytes) =>
        Math.Min(
            CalculateMaxEnvelopePayloadBytes(serializer, instanceId, targetControllerId, maxDatagramBytes),
            CalculateMaxEnvelopePayloadBytes(serializer, instanceId, sourceControllerId, maxDatagramBytes));

    // Binary-searches the largest payload whose relay envelope naming the controller fits one datagram.
    private static int CalculateMaxEnvelopePayloadBytes(
        ICommonSerializer serializer,
        string instanceId,
        string controllerId,
        int maxDatagramBytes)
    {
        if (maxDatagramBytes <= 0) return 0;

        bool Fits(int payloadBytes) =>
            serializer.Serialize(new RelayPacket(
                DeliveryMethod.Unreliable,
                instanceId,
                controllerId,
                new byte[payloadBytes])).Length <= maxDatagramBytes;

        if (!Fits(0)) return 0;

        int low = 0;
        int high = maxDatagramBytes;
        while (low < high)
        {
            int candidate = low + ((high - low + 1) / 2);
            if (Fits(candidate))
                low = candidate;
            else
                high = candidate - 1;
        }

        return low;
    }

    internal static DeliveryMethod? SelectDeliveryMethod(
        IPacket packet,
        int serializedLength,
        int maxSinglePacketSize)
    {
        DeliveryMethod method = packet.DeliveryMethod;
        bool fragmentable = method == DeliveryMethod.ReliableOrdered || method == DeliveryMethod.ReliableUnordered;
        if (fragmentable || serializedLength <= Math.Min(maxSinglePacketSize, SafeSinglePacketBytes))
        {
            return method;
        }

        return IsMovementPacket(packet) ? null : DeliveryMethod.ReliableUnordered;
    }

    private static bool IsMovementPacket(IPacket packet) =>
        packet.PacketType == PacketType.Movement || packet.PacketType == PacketType.MountMovement;

    // Returns the method the packet left with, or null when it was dropped as an oversized movement packet.
    private DeliveryMethod? Send(NetPeer netPeer, IPacket packet, byte[] data)
    {
        DeliveryMethod? selectedMethod = SelectDeliveryMethod(
            packet,
            data.Length,
            netPeer.GetMaxSinglePacketSize(packet.DeliveryMethod));
        if (!selectedMethod.HasValue) return null;

        DeliveryMethod method = selectedMethod.Value;
        bool fragmentable = method == DeliveryMethod.ReliableOrdered || method == DeliveryMethod.ReliableUnordered;

        try
        {
            netPeer.Send(data, method);
            return method;
        }
        catch (TooBigPacketException) when (!fragmentable)
        {
            DeliveryMethod? retryMethod = SelectDeliveryMethod(packet, data.Length, 0);
            if (retryMethod.HasValue)
                netPeer.Send(data, retryMethod.Value);
            return retryMethod;
        }
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        int generation;
        bool mapped;
        List<NetPeer> peersToDisconnect = null;
        lock (peerGate)
        {
            if (instanceId == null) return;
            generation = instanceGeneration;
            mapped = mappedPeerControllers.ContainsKey(peer);
            int bytes = reader.AvailableBytes;
            if (!TryGetTrackedController(peer, out var controllerId) ||
                missionContext.IsUpdateStreamIncomplete(controllerId))
            {
                GetReceiveDiagnostics(peer).Record(ReceivePathEvent.UnmappedDrop, bytes);
                return;
            }

            bool reliable = deliveryMethod.IsReliable();
            if (ShouldBufferReliable(peer, mapped, deliveryMethod))
            {
                if (TryBufferReliablePayload(peer, reader, deliveryMethod))
                {
                    GetReceiveDiagnostics(peer).Record(ReceivePathEvent.PendingReliableBuffered, bytes);
                    return;
                }
                GetReceiveDiagnostics(peer).Record(ReceivePathEvent.UnmappedDrop, bytes);
                peersToDisconnect = FailOverflowedPeer(peer, mapped);
            }
            else
            {
                GetReceiveDiagnostics(peer).Record(
                    mapped ? ReceivePathEvent.MappedReceive : ReceivePathEvent.UnmappedDrop, bytes);
                if (!mapped) return;
                if (battleBenchmark?.IsRecording == true && mappedPeerControllers.TryGetValue(peer, out string sender))
                {
                    battleBenchmark.RecordReceived(sender, reliable, bytes);
                }
            }
        }

        if (peersToDisconnect != null)
        {
            foreach (NetPeer failedPeer in peersToDisconnect)
                netManager.DisconnectPeer(failedPeer);
            return;
        }

        try
        {
            HandleReceivedPayload(peer, reader.GetRemainingBytes(), generation, deliveryMethod: deliveryMethod);
        }
        catch (Exception ex)
        {
            Logger.Error(
                ex,
                "Failed to process a mission payload from {Peer} ({DeliveryMethod})",
                peer,
                deliveryMethod);
        }
    }

    // Caller holds peerGate.
    private List<NetPeer> FailOverflowedPeer(NetPeer peer, bool mapped)
    {
        if (pendingReliablePayloads.TryGetValue(peer, out var pending))
        {
            string controller = pending.WaitingStream?.ControllerId ?? pending.AwaitingMembership?.ControllerId;
            if (controller != null) return FailUpdateStream(controller, "pending reliable payload limit exceeded");
        }

        Logger.Warning("Disconnecting mission peer {Peer}: pending reliable payload limit exceeded", peer);
        RemovePeerTracking(peer, out _);
        if (mapped) missionContext.RemovePeer(peer);
        return new List<NetPeer> { peer };
    }

    private bool ShouldBufferReliable(NetPeer peer, bool mapped, DeliveryMethod deliveryMethod)
    {
        if (!deliveryMethod.IsReliable()) return false;
        if (!mapped) return true;
        if (!pendingReliablePayloads.TryGetValue(peer, out var pending)) return false;
        if (pending.WaitingStream == null) return true;

        // Unordered payloads don't wait for a held stream.
        return deliveryMethod == DeliveryMethod.ReliableOrdered;
    }

    // Caller holds peerGate. Leaves direct null when the payload is refused.
    private bool TryAdmitPayload(
        NetPeer peer,
        int? generation,
        Guid? streamId,
        DeliveryMethod deliveryMethod,
        out string controllerId,
        out ReceivedDirectStream direct)
    {
        controllerId = null;
        direct = null;
        if (generation.HasValue && (instanceId == null || generation.Value != instanceGeneration)) return false;

        mappedPeerControllers.TryGetValue(peer, out controllerId);
        if (streamId.HasValue)
        {
            if (!pendingReliablePayloads.TryGetValue(peer, out var releasing) ||
                releasing.WaitingStream is not ReceivedDirectStream releasingStream ||
                releasingStream.Id != streamId)
                return false;
            controllerId = releasingStream.ControllerId;
        }
        else if (generation.HasValue && controllerId == null)
        {
            return false;
        }

        if (controllerId != null && missionContext.IsUpdateStreamIncomplete(controllerId)) return false;
        if (deliveryMethod == DeliveryMethod.ReliableOrdered && controllerId != null)
        {
            string admittedControllerId = controllerId;
            direct = receivedDirectStreams.Values.FirstOrDefault(stream =>
                stream.ControllerId == admittedControllerId && ReferenceEquals(peer, stream.Peer));
        }

        return true;
    }

    internal void HandleReceivedPayload(NetPeer peer, byte[] serializedPacket, int? generation = null,
        Guid? streamId = null, DeliveryMethod deliveryMethod = DeliveryMethod.ReliableOrdered)
    {
        ReceivedDirectStream direct = null;
        string controllerId = null;
        lock (peerGate)
        {
            if (!TryAdmitPayload(peer, generation, streamId, deliveryMethod, out controllerId, out direct)) return;
        }

        try
        {
            object received = serializer.Deserialize(serializedPacket);
            lock (peerGate)
            {
                // Admission can change while deserialization is blocked, so do not dispatch a
                // payload that was invalidated by a credential, departure or mission transition.
                string initialControllerId = controllerId;
                if (!TryAdmitPayload(peer, generation, streamId, deliveryMethod, out controllerId, out direct)) return;
                if (!streamId.HasValue && generation.HasValue && controllerId != initialControllerId) return;
                battleBenchmark?.RecordPayloadReceived(received, serializedPacket.Length);
                if (battleBenchmark?.IsRecording == true && mappedPeerControllers.TryGetValue(peer, out string sender))
                    battleBenchmark.RecordReliableMessagesReceived(sender, received, serializedPacket.Length);

                // Release calls pass streamId, so their owner already established the queue order. Only the regular direct poller needs this reservation before teardown.
                if (!streamId.HasValue && received is NetworkSpawnBattleAgents spawn)
                {
                    // Reserve the spawn's queue position before a departure can invalidate this peer.
                    int admittedGeneration = instanceGeneration;
                    GameThread.EnqueueSafe(() =>
                    {
                        lock (peerGate)
                        {
                            if (admittedGeneration != instanceGeneration ||
                                (controllerId != null && missionContext.IsUpdateStreamIncomplete(controllerId))) return;
                        }
                        messagePacketHandler.PublishEvent(peer, spawn);
                    });
                    return;
                }

                if (received is NetworkMissionDirectStreamStarted streamStart)
                {
                    // The start marker establishes the stream and is excluded from its payload count.
                    direct = null;
                    AcceptDirectStreamStarted(peer, streamStart);
                    return;
                }
            }

            // Handlers can block on the game thread, so never hold a teardown lock across dispatch.
            if (received is IPacket packet)
            {
#if DEBUG
                if (packet is AgentActionPacket actionPacket)
                {
                    MissionActionDiagnostics.RecordActionPacketReceived(
                        actionPacket,
                        serializedPacket.Length);
                }
#endif
                packetManager.HandleReceive(peer, packet);
            }
            else if (received is IMessage message)
            {
                messagePacketHandler.PublishEvent(peer, message);
            }
            else
            {
                Logger.Error(
                    "Received mission payload deserialized to neither IPacket nor IMessage: {Type}",
                    received?.GetType());
            }
        }
        finally
        {
            direct?.MarkPublished();
        }
    }

}
