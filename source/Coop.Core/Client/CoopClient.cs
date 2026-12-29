using Common;
using Common.BattleBenchmark;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Session;
using Coop.Core.Common.Network;
using Coop.Core.Common.Services.Connection.Messages;
using Coop.Core.Common.Session.Messages;
using Coop.Core.Common;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.UI;
using LiteNetLib;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using TaleWorlds.Localization;

namespace Coop.Core.Client;

/// <summary>
/// Client used for Coop
/// </summary>
public interface ICoopClient : IRelayNetwork, IUpdateable, INetEventListener, IDisposable
{
}

/// <inheritdoc cref="ICoopClient"/>
public partial class CoopClient : CoopNetworkBase, ICoopClient
{
    public override int Priority => 0;
    // The client's relays name the target controller, its mission route.
    protected override bool RecordsRelayRoutes => true;
    public IPEndPoint ServerEndpoint { get; private set; }

    private static readonly ILogger Logger = LogManager.GetLogger<CoopClient>();
    // A booting server answers each attempt at once, so retry sooner than after a timeout.
    private static readonly TimeSpan ServerLoadingRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ConnectionFailedRetryDelay = TimeSpan.FromSeconds(3);
    // A failed wake and a moved server both show only as silence, so ask again before giving up.
    private const int MaxRentedServerRequests = 3;
    private readonly IMessageBroker messageBroker;
    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IRentedServerLocator rentedServerLocator;
    private readonly CancellationToken sessionToken;
    // Set while the rental service decides where to dial; null when the entered address is dialed as it is.
    private Guid? rentedServer;
    private int rentedServerRequestsLeft;
    private bool isConnected = false;
    private bool reconnectPending = false;
    private DateTime reconnectAfter = DateTime.MinValue;

    public CoopClient(
        INetworkConfig config,
        IMessageBroker messageBroker,
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        ICommonSerializer serializer,
        IReliableMessageBatcher<NetPeer> reliableMessageBatcher,
        CancellationTokenSource sessionCancellation,
        IRentedServerLocator rentedServerLocator,
        // Optional so the tests that build this client directly don't need a recorder.
        IBattleBenchmarkRecorder battleBenchmark = null)
        : base(config, serializer, reliableMessageBatcher, sessionCancellation, battleBenchmark)
    {
        this.messageBroker = messageBroker;
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.rentedServerLocator = rentedServerLocator;
        sessionToken = sessionCancellation.Token;
    }

    public override void OnConnectionRequest(ConnectionRequest request)
    {
        request.Reject();
    }

    public override void OnNetworkError(IPEndPoint endPoint, SocketError socketError)
    {
        // Common during auto-connect: server not yet listening when client attempts connection.
        // Log and continue — LiteNetLib will keep retrying within the DisconnectTimeout window.
        Logger.Warning("Network error from {EndPoint}: {SocketError}", endPoint, socketError);
    }

    public override void OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {
        
    }

    public override void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        try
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
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to process packet");
        }
    }

    public override void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
        Logger.Warning("Received unconnected message from {EndPoint}", remoteEndPoint);
    }

    public override void OnPeerConnected(NetPeer peer)
    {
        if(isConnected == false)
        {
            isConnected = true;

            var connected = new TextObject("{=str_coop_connection_connected_wait_transfer}Connected! Please wait for transfer");
            messageBroker.Publish(this, new ShowLocalizedInformation(connected));
            messageBroker.Publish(this, new NetworkConnected());
        }
    }

    public override void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        if (!isConnected && disconnectInfo.Reason == DisconnectReason.ConnectionRejected)
        {
            var rejectCode = ConnectionRejectPayload.Read(disconnectInfo.AdditionalData, out byte loadProgress);
            if (rejectCode == ConnectionRejectCode.ServerLoading)
            {
                Logger.Debug("Server is loading ({Progress}%), retrying", loadProgress);
                messageBroker.Publish(this, new ServerLoadProgressReceived(loadProgress));
                ScheduleReconnect(ServerLoadingRetryDelay);
                return;
            }

            reconnectPending = false;

            Logger.Warning("Connection rejected by server: {Reason}", rejectCode);
            EndJoin(GetRejectMessage(rejectCode));
            return;
        }

        if (isConnected == true)
        {
            isConnected = false;
            var serverReason = ReadDisconnectReason(disconnectInfo);
            messageBroker.Publish(this, new SendInformationMessage(disconnectInfo.Reason.ToString()));
            var info = WithoutReader(disconnectInfo);
            messageBroker.Publish(this, new NetworkDisconnected(info, serverReason));
        }
        else if (rentedServer != null && rentedServerRequestsLeft == 0)
        {
            Logger.Warning("Rented server {ServerGuid} at {Endpoint} never answered, giving up", rentedServer, ServerEndpoint);
            EndJoin(new TextObject("{=str_coop_connection_rented_not_answering}" +
                "The server did not answer. It may have failed to wake up. Try joining again in a few minutes."));
        }
        else
        {
            // During auto-connect, the client may attempt to connect before the server has finished
            // registering game objects and opened joining. Schedule a retry until it's accepted.
            Logger.Warning("Connection attempt to {Endpoint} failed ({Reason}), retrying in {DelaySeconds} seconds...",
                ServerEndpoint, disconnectInfo.Reason, ConnectionFailedRetryDelay.TotalSeconds);
            var retryingText = new TextObject("{=str_coop_connection_retrying}Retrying connection to server...");
            messageBroker.Publish(this, new ShowLocalizedInformation(retryingText));
            // Makes the retry ask again where the server is.
            if (rentedServer != null) ServerEndpoint = null;
            ScheduleReconnect(ConnectionFailedRetryDelay);
        }
    }

    // Ends a join that never connected and tells the player why.
    private void EndJoin(TextObject reason)
    {
        GameThread.RunSafe(() =>
        {
            messageBroker.Publish(this, new SendPopupMessage(reason));
            messageBroker.Publish(this, new EndCoopMode());
        }, context: nameof(EndJoin));
    }

    // Arms Update to reconnect once delay has passed.
    private void ScheduleReconnect(TimeSpan delay)
    {
        reconnectAfter = DateTime.UtcNow + delay;
        reconnectPending = true;
    }

    private static string ReadDisconnectReason(DisconnectInfo disconnectInfo)
    {
        var data = disconnectInfo.AdditionalData;
        if (data == null || data.IsNull) return null;
        if (disconnectInfo.Reason != DisconnectReason.RemoteConnectionClose) return null;

        try
        {
            string reason = data.GetString(PeerTerminator.MaxReasonLength);
            return data.EndOfData ? reason : null;
        }
        catch (ArgumentException ex)
        {
            // GetString throws ArgumentException subtypes on short data or invalid UTF-8.
            Logger.Warning(ex, "Server sent a malformed disconnect reason");
            return null;
        }
    }

    private static TextObject GetRejectMessage(ConnectionRejectCode rejectCode)
    {
        switch (rejectCode)
        {
            case ConnectionRejectCode.IncorrectPassword:
                return new TextObject("{=str_coop_connection_rejected_incorrect_password}The server password is incorrect.");
            case ConnectionRejectCode.ServerRestarting:
                return ConnectionTexts.ServerRestarting;
            default:
                return new TextObject("{=str_coop_connection_rejected}The server rejected the connection.");
        }
    }

    /// <summary>Opens the client socket on the configured bind address and connects to the configured server.</summary>
    public override void Start()
    {
        var connecting = new TextObject("{=str_coop_connection_connecting}Connecting...");
        messageBroker.Publish(this, new ShowLocalizedInformation(connecting));

        if (isConnected)
        {
            return;
        }

        reconnectPending = false;
        reconnectAfter = DateTime.MinValue;

        bool isRentedServer = RentedServerAddress.TryGetServerGuid(Config.Address, out var serverGuid);
        rentedServer = isRentedServer ? serverGuid : (Guid?)null;
        rentedServerRequestsLeft = MaxRentedServerRequests;
        ServerEndpoint = isRentedServer ? null : ResolveEnteredEndpoint();

        if (!HasCompatibleLiteNetLib()) return;

        netManager.Start(Config.BindAddressIPv4, Config.BindAddressIPv6, 0);

        // Locating the server blocks, so it is left to the poller instead of the game thread.
        if (isRentedServer) ScheduleReconnect(TimeSpan.Zero);
        StartNetworkPoller();
        if (isRentedServer) return;

        Logger.Information("Attempting connection to {Endpoint}...", ServerEndpoint);
        netManager.Connect(ServerEndpoint, Config.Token);
    }

    // Points ServerEndpoint at the rented server, or at the entered address when the service doesn't know it. False ends the join.
    private bool TryLocateRentedServer()
    {
        rentedServerRequestsLeft--;
        var location = WaitWithinSession(rentedServerLocator.LocateAsync(rentedServer.Value, sessionToken));
        if (location.Refusal != null)
        {
            EndJoin(location.Refusal);
            return false;
        }

        if (location.Endpoint != null)
        {
            ServerEndpoint = location.Endpoint;
            Logger.Information("Rented server {ServerGuid} is at {Endpoint}", rentedServer, ServerEndpoint);
            return true;
        }

        rentedServer = null;
        try
        {
            ServerEndpoint = WaitWithinSession(Task.Run(ResolveEnteredEndpoint));
            return true;
        }
        catch (Exception ex) when (ex is SocketException || ex is InvalidOperationException)
        {
            Logger.Warning(ex, "Could not resolve {Address}", Config.Address);
            EndJoin(CoopMenuTexts.AddressNotResolved(ex.Message));
            return false;
        }
    }

    // Waits on the session too, because a DNS lookup can't be cancelled and would hold up a player's cancel.
    private T WaitWithinSession<T>(Task<T> task)
    {
        Task.WaitAny(new Task[] { task }, sessionToken);
        return task.GetAwaiter().GetResult();
    }

    private bool HasCompatibleLiteNetLib()
    {
        if (typeof(NetManager).GetMethod(nameof(NetManager.PollEvents), new[] { typeof(int) }) != null)
            return true;

        var assembly = typeof(NetManager).Assembly;
        var path = assembly.Location;
        string sha256 = "unavailable";
        try
        {
            using (var stream = File.OpenRead(path))
            using (var hasher = SHA256.Create())
                sha256 = BitConverter.ToString(hasher.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            Logger.Warning(ex, "Could not hash loaded LiteNetLib assembly at {Path}", path);
        }

        Logger.Error("Loaded LiteNetLib lacks NetManager.PollEvents(Int32): path={Path}, version={Version}, sha256={Sha256}",
            path, assembly.GetName().Version, sha256);
        // Let the join caller return before teardown, and keep its popup after session cancellation.
        using (GameThread.ActivateCancellation(CancellationToken.None))
        {
            GameThread.EnqueueSafe(() =>
            {
                var incompatible = new TextObject("{=str_coop_connection_incompatible_litenetlib}" +
                    "Bannerlord loaded a LiteNetLib.dll that Coop cannot use. Close the game, check Coop_client.log for its loaded path, then remove or update that copy and reinstall Coop. If joining still fails, send the new log to support.");
                messageBroker.Publish(this, new SendPopupMessage(incompatible));
                messageBroker.Publish(this, new EndCoopMode());
            }, context: "IncompatibleLiteNetLib");
        }
        return false;
    }

    // The address and port from the configuration, resolved through DNS when it is a host name.
    private IPEndPoint ResolveEnteredEndpoint() =>
        new IPEndPoint(ResolveConnectAddress(Config.Address, preferIPv6: false), Config.Port);

    // Overridden in tests, so they need no DNS.
    protected virtual IPAddress[] LookUpHost(string host) => Dns.GetHostAddresses(host);

    private IPAddress ResolveConnectAddress(string address, bool preferIPv6)
    {
        if (IPAddress.TryParse(address, out var parsed))
            return parsed;

        var addresses = LookUpHost(address)
            .Where(IsUsableConnectAddress)
            .ToArray();

        var preferredFamily = preferIPv6
            ? AddressFamily.InterNetworkV6
            : AddressFamily.InterNetwork;

        var fallbackFamily = preferIPv6
            ? AddressFamily.InterNetwork
            : AddressFamily.InterNetworkV6;

        return addresses.FirstOrDefault(x => x.AddressFamily == preferredFamily)
            ?? addresses.FirstOrDefault(x => x.AddressFamily == fallbackFamily)
            ?? throw new InvalidOperationException($"Could not resolve usable address: {address}");
    }

    private static bool IsUsableConnectAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return true;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.IsIPv6LinkLocal
                && !address.IsIPv6Multicast
                && !address.IsIPv6SiteLocal;
        }

        return false;
    }

    public override void Update(TimeSpan frameTime)
    {
#if DEBUG
        if (Interlocked.Exchange(ref transportDropRequested, 0) != 0)
        {
            // Close between polls so no local disconnect handler takes the client out of the mission.
            netManager.Stop();
            return;
        }
#endif

        netManager.PollEvents();

        // Send any sub-budget aggregated messages so nothing waits longer than one poll interval.
        FlushPendingMessages();

        if (reconnectPending && DateTime.UtcNow >= reconnectAfter)
        {
            reconnectPending = false;
            if (ServerEndpoint == null && !TryLocateRentedServer()) return;
            netManager.Connect(ServerEndpoint, Config.Token);
        }
    }

    public override void SendAll(IPacket packet)
    {
        SendAll(netManager, packet);
    }

    public override void SendAllBut(NetPeer netPeer, IPacket packet)
    {
        SendAllBut(netManager, netPeer, packet);
    }
}
