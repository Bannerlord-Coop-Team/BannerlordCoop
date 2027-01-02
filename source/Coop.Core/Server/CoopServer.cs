using Common;
using Common.BattleBenchmark;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.Network.Messages;
using Common.PacketHandlers;
using Common.Serialization;
using Coop.Core.Common.Network;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.ServerLoad;
using Coop.Core.Server.Services.Session.Messages;
using Coop.Core.Server.Services.Shutdown;
using Coop.Core.Server.Services.Time;
using GameInterface.Configuration;
using GameInterface.Services.Entity;
using LiteNetLib;
using LiteNetLib.Utils;
using Serilog;
using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Coop.Core.Server;

/// <summary>
/// Server used for Coop
/// </summary>
public interface ICoopServer : INetwork, INatPunchListener, IDisposable
{
}

/// <inheritdoc cref="ICoopServer"/>
public class CoopServer : CoopNetworkBase, ICoopServer
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopServer>();

    public const string ServerControllerId = "Server";

    public override int Priority => 0;

    private readonly IMessageBroker messageBroker;
    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IConnectionMessageQueue connectionMessageQueue;
    private readonly IServerJoinAdmission joinAdmission;
    private readonly IServerLoadProgress loadProgress;
    private readonly IPeerTerminator peerTerminator;
    // Buffers per-change sends and merges them into one send per key. Drained each tick in Update.
    private readonly ISendCoalescer coalescer;
    // Lazy breaks the construction cycle: the manager depends on ITimeControlInterface, which depends
    // on INetwork (this server). It is only needed each Update, so deferring construction is fine.
    private readonly Lazy<IOverloadedPeerManager> overloadedPeerManager;
    private readonly IUnresponsiveBattleHostManager unresponsiveBattleHostManager;

    // Co-hosted NAT-punch rendezvous for P2P instances (taverns etc.). The server's NetManager
    // already has NatPunchEnabled; the MissionManager answers the introduction requests.
    private readonly IMissionManager missionManager;
    private readonly IUdpBindDiagnostics bindDiagnostics;
    private readonly IModConfig modConfig;

    public CoopServer(
        INetworkConfig configuration,
        IMessageBroker messageBroker,
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IConnectionMessageQueue connectionMessageQueue,
        IServerJoinAdmission joinAdmission,
        IServerLoadProgress loadProgress,
        IPeerTerminator peerTerminator,
        IControllerIdProvider controllerIdProvider,
        IMissionManager missionManager,
        Lazy<IOverloadedPeerManager> overloadedPeerManager,
        IUnresponsiveBattleHostManager unresponsiveBattleHostManager,
        ISendCoalescer coalescer,
        IUdpBindDiagnostics bindDiagnostics,
        ICommonSerializer serializer,
        IReliableMessageBatcher<NetPeer> reliableMessageBatcher,
        CancellationTokenSource sessionCancellation,
        IModConfig modConfig,
        // Optional so the tests that build this server directly don't need a recorder.
        IBattleBenchmarkRecorder battleBenchmark = null)
        : base(configuration, serializer, reliableMessageBatcher, sessionCancellation, battleBenchmark)
    {
        // Dependancy assignment
        this.messageBroker = messageBroker;
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.connectionMessageQueue = connectionMessageQueue;
        this.joinAdmission = joinAdmission;
        this.loadProgress = loadProgress;
        this.peerTerminator = peerTerminator;
        this.missionManager = missionManager;
        this.overloadedPeerManager = overloadedPeerManager;
        this.unresponsiveBattleHostManager = unresponsiveBattleHostManager;
        this.coalescer = coalescer;
        this.bindDiagnostics = bindDiagnostics;
        this.modConfig = modConfig;

        // Netmanager initialization
        netManager.NatPunchEnabled = true;
        netManager.NatPunchModule.Init(this);

        controllerIdProvider.SetControllerId(ServerControllerId);
    }

    public override void OnConnectionRequest(ConnectionRequest request)
    {
        // A connection check such as the tools' Check server button sends no full join data.
        if (!HasPasswordData(request.Data))
        {
            Logger.Information("Client connection rejected for {Endpoint}: incomplete join data", request.RemoteEndPoint);
            Reject(request, ConnectionRejectCode.IncorrectPassword);
            return;
        }

        string suppliedPassword;
        try
        {
            suppliedPassword = request.Data.GetString(ConnectionPassword.MaxLength);
        }
        catch (Exception)
        {
            Logger.Warning("Client connection rejected for {Endpoint}: malformed password data", request.RemoteEndPoint);
            Reject(request, ConnectionRejectCode.IncorrectPassword);
            return;
        }

        if (!ConnectionPassword.IsAccepted(Config.Token, suppliedPassword))
        {
            Logger.Warning("Client connection rejected for {Endpoint}: incorrect password", request.RemoteEndPoint);
            Reject(request, ConnectionRejectCode.IncorrectPassword);
            return;
        }

        // Checked after the password, so a wrong password learns nothing about loading or a pending restart.
        byte? progress = loadProgress.Current;
        if (progress.HasValue)
        {
            Logger.Debug("Client connection rejected for {Endpoint}: the server is loading ({Progress}%)", request.RemoteEndPoint, progress.Value);
            request.Reject(ConnectionRejectPayload.WriteServerLoading(progress.Value));
            return;
        }

        if (!joinAdmission.IsOpen)
        {
            Logger.Information("Client connection rejected for {Endpoint}: the server is restarting", request.RemoteEndPoint);
            Reject(request, ConnectionRejectCode.ServerRestarting);
            return;
        }

        // Accept counts the peer at once, so requests answered in the same poll can't overshoot the limit.
        int maxPlayers = modConfig.Data.ModOptions?.MaxPlayers ?? ModOptionsData.UnlimitedPlayers;
        if (maxPlayers > ModOptionsData.UnlimitedPlayers && netManager.ConnectedPeersCount >= maxPlayers)
        {
            Logger.Information("Client connection rejected for {Endpoint}: the server is full ({MaxPlayers} players)", request.RemoteEndPoint, maxPlayers);
            Reject(request, ConnectionRejectCode.ServerFull);
            return;
        }

        Logger.Information("Client connection accepted for {Endpoint}", request.RemoteEndPoint);
        request.Accept();
    }

    // LiteNetLib prefixes a string with its byte count plus one, and GetString reads that many bytes without checking they arrived.
    private static bool HasPasswordData(NetDataReader data)
    {
        if (data.AvailableBytes < sizeof(ushort)) return false;

        int byteCount = Math.Max(data.PeekUShort() - 1, 0);
        return data.AvailableBytes - sizeof(ushort) >= byteCount;
    }

    private static void Reject(ConnectionRequest request, ConnectionRejectCode code) => request.Reject(ConnectionRejectPayload.Write(code));

    public void OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        missionManager.HandleIntroductionRequest(netManager.NatPunchModule, localEndPoint, remoteEndPoint, token);
    }

    public void OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token)
    {
        // Not used on server
    }

    public override void OnNetworkError(IPEndPoint endPoint, SocketError socketError)
    {
        Logger.Warning("Network error from {EndPoint}: {SocketError}", endPoint, socketError);
    }

    public override void OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {

    }

    public override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        byte[] payload = reader.GetRemainingBytes();
        object received = serializer.Deserialize(payload);
        battleBenchmark?.RecordPayloadReceived(received, payload.Length);

        if (received is IPacket packet)
        {
            packetManager.HandleReceive(peer, packet);
        }
        else if (received is IMessage message)
        {
            messagePacketHandler.PublishEvent(peer, message);
        }
        else
        {
            Logger.Error("Received payload deserialized to neither IPacket nor IMessage: {Type}", received?.GetType());
        }
    }

    public override void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
        Logger.Warning("Received unconnected message from {EndPoint}", remoteEndPoint);
    }

    public override void OnPeerConnected(NetPeer peer)
    {
        // Registered inside `TryAdmit`, so a shutdown closing joins either drains this peer or it never joins.
        if (joinAdmission.TryAdmit(() => messageBroker.Publish(this, new PlayerConnected(peer)))) return;

        Logger.Information("Client {Peer} disconnected before joining: the server is restarting", peer.Id);
        peerTerminator.Disconnect(peer, DisconnectReasons.ServerRestarting);
    }

    public override void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        var info = WithoutReader(disconnectInfo);
        PlayerDisconnected message = new PlayerDisconnected(peer, info);
        messageBroker.Publish(this, message);
    }

    public override void Update(TimeSpan frameTime)
    {
        overloadedPeerManager.Value.CheckForOverloadedPeers();
        // Before the poll, so a host dropped here is reported as disconnected in this same update.
        unresponsiveBattleHostManager.DisconnectUnresponsiveHosts();

        netManager.PollEvents();
        netManager.NatPunchModule.PollEvents();

        // Drain this tick's coalesced sends. Update runs on the poll thread, but creates and destroys
        // send on the game thread, so we marshal the flush there too: that keeps each merged SendAll
        // ordered behind an object's create and ahead of its destroy, and off netPeer.Send's non-thread-safe
        // path. Inert until a send path enqueues, so the guard avoids queueing an empty flush every tick.
        if (coalescer.HasPending)
        {
            GameThread.RunSafe(() => coalescer.Flush(this));
        }

        // Send any sub-budget aggregated messages so nothing waits longer than one poll interval.
        FlushPendingMessages();
    }

    /// <summary>Binds the configured address and port and starts polling, or logs why the bind failed.</summary>
    public override void Start()
    {
        Logger.Information("Server starting on port {Port}", Config.Port);

        if (netManager.Start(Config.BindAddressIPv4, Config.BindAddressIPv6, Config.Port))
        {
            Logger.Information("Server listening on UDP port {Port}", netManager.LocalPort);
            StartNetworkPoller();
            messageBroker.Publish(this, new ServerListening());
            return;
        }

        // LiteNetLib returns false without binding when it is already running.
        if (netManager.IsRunning)
        {
            Logger.Warning("Server is already listening on UDP port {Port}; ignoring the second start", netManager.LocalPort);
            return;
        }

        UdpBindFailure failure = bindDiagnostics.Describe(Config.BindAddressIPv4, Config.Port);
        Logger.Error("Server failed to bind UDP port {Port} ({SocketError:l}): {Detail:l}", Config.Port, failure.Error, failure.Detail);
    }

    public override void SendAll(IPacket packet)
    {
        SendAll(netManager, packet);
    }

    public override void SendAllBut(NetPeer ignoredPeer, IPacket packet)
    {
        SendAllBut(netManager, ignoredPeer, packet);
    }

    // Every per-peer send funnels through here, so a still-loading peer's world deltas are dropped
    // (pre-save) or held (loading) instead of sent live — broadcasts and direct sends alike. The queue
    // replays the held ones during the join barriers. Connection-level traffic that must always reach a
    // mid-join peer (the save, the join handshake) uses SendImmediate to bypass this.
    public override void Send(NetPeer netPeer, IPacket packet)
    {
        if (connectionMessageQueue.TryHandleBroadcast(netPeer, packet)) return;
        base.Send(netPeer, packet);
    }
}
