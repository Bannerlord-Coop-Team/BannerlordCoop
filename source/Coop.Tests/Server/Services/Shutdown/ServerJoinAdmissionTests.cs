using Autofac;
using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.Network.Messages;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Common.Configuration;
using Coop.Core.Common.Services.Connection.Messages;
using Coop.Core.Common.Session;
using Coop.Core.Server;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Kingdoms;
using Coop.Core.Server.Services.MobileParties;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.Services.Save.Messages;
using Coop.Core.Server.Services.ServerLoad;
using Coop.Core.Server.Services.Session.Messages;
using Coop.Core.Server.Services.Shutdown;
using Coop.Core.Server.Services.Time;
using GameInterface.Configuration;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Handlers;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Save.Messages;
using GameInterface.Services.UI.Messages;
using LiteNetLib;
using LiteNetLib.Utils;
using Moq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Coop.Core.Common.Network;

namespace Coop.Tests.Server.Services.Shutdown;

/// <summary>Drives <see cref="CoopServer.OnConnectionRequest"/>, <see cref="CoopServer.OnPeerConnected"/> and the client reject popup over loopback.</summary>
public class ServerJoinAdmissionTests
{
    private const string Password = "join-admission-test";
    private const string RestartingPopup = "The server is restarting. Try again in a few minutes.";
    private const string FullPopup = "The server is full. Try again later.";
    private const string PasswordPopup = "The server password is incorrect.";
    private const string SaveName = "MP";
    private const string RetryingNotice = "Retrying connection to server...";
    // LiteNetLib datagram layout the external waker answers with.
    private const byte PacketPropertyMask = 0x1F;
    private const byte ConnectRequestProperty = 0x05;
    private const byte ConnectionNumberMask = 0x60;
    private const byte DisconnectProperty = 0x07;
    private const int ConnectTimeOffset = 5;
    private const int WakerReplyLength = 11;

    [Fact]
    public void Admission_StartsOpenAndTogglesBothWays()
    {
        var admission = new ServerJoinAdmission();
        Assert.True(admission.IsOpen);

        admission.Close();
        Assert.False(admission.IsOpen);

        admission.Open();
        Assert.True(admission.IsOpen);
    }

    [Fact]
    public void ClosedJoins_CorrectPassword_ShowsTheRestartingPopup()
    {
        Assert.Equal(RestartingPopup, ConnectAndReadPopup(joinsOpen: false, Password));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WrongPassword_IsRefusedForThePasswordWhetherOrNotJoinsAreClosed(bool joinsOpen)
    {
        Assert.Equal(PasswordPopup, ConnectAndReadPopup(joinsOpen, "wrong"));
    }

    [Theory]
    [InlineData("", "This server needs a password. Ask its owner.")]
    [InlineData("wrong", PasswordPopup)]
    public void DirectPasswordReject_AsksForThePasswordWithoutASecondPopup(string suppliedPassword, string expectedPrompt)
    {
        using var broker = new TestMessageBroker();
        RunLoopback(broker, joinsOpen: true, suppliedPassword,
            () => broker.GetMessagesFromType<EndCoopMode>().Any(), intent: JoinIntent.PlayerDirect);

        Assert.Empty(broker.GetMessagesFromType<SendPopupMessage>());
        Assert.Equal(expectedPrompt, Assert.Single(broker.GetMessagesFromType<EndCoopMode>()).PasswordPrompt?.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectRetry_KeepsTheDestinationAndInvitesAfterTeardown(bool enableSteamInvites)
    {
        var builder = new ContainerBuilder();
        var config = new NetworkConfig { Address = "::1", Port = 4300, Token = "wrong" };
        var advertisement = new SessionAdvertisementConfig { EnableSteamInvites = enableSteamInvites };
        builder.RegisterInstance(config).As<INetworkConfig>();
        builder.RegisterInstance(advertisement);

        Func<string, AttemptJoin> retry;
        using (var session = builder.Build())
        {
            retry = CoopartiveMultiplayerExperience.CaptureDirectJoin(session);
        }

        var join = retry(Password);
        Assert.Equal(IPAddress.IPv6Loopback, join.Address);
        Assert.Equal(4300, join.Port);
        Assert.Equal(enableSteamInvites, join.EnableSteamInvites);
        Assert.Equal(Password, join.Password);
    }

    [Fact]
    public void OpenJoins_CorrectPassword_Connects()
    {
        using var broker = new TestMessageBroker();
        RunLoopback(broker, joinsOpen: true, Password,
            () => broker.GetMessagesFromType<NetworkConnected>().Any());

        Assert.Empty(broker.GetMessagesFromType<SendPopupMessage>());
    }

    [Theory]
    [InlineData(false, Password, RestartingPopup, JoinIntent.PlayerDirect)]
    [InlineData(true, "wrong", PasswordPopup, JoinIntent.AutoConnect)]
    [InlineData(true, "wrong", PasswordPopup, JoinIntent.PlayerSteam)]
    [InlineData(true, "wrong", PasswordPopup, JoinIntent.HostLoopback)]
    public void RejectPopup_OutlivesTheTeardownThatEndsTheSession(
        bool joinsOpen, string suppliedPassword, string expected, JoinIntent intent)
    {
        using var broker = new TestMessageBroker();
        var shown = new ConcurrentQueue<string>();
        using var popups = new PopupMessageHandler(broker, shown.Enqueue);
        using var session = new CancellationTokenSource();
        // The EndCoopMode teardown runs inline on the game thread and cancels the session.
        Action<MessagePayload<EndCoopMode>> tearDown = _ => session.Cancel();
        broker.Subscribe(tearDown);

        RunLoopback(broker, joinsOpen, suppliedPassword, () => !shown.IsEmpty, session, intent);

        Assert.Null(Assert.Single(broker.GetMessagesFromType<EndCoopMode>()).PasswordPrompt);
        Assert.Equal(expected, Assert.Single(shown));
        GC.KeepAlive(tearDown);
    }

    [Fact]
    public void LoadingServer_WrongPassword_IsRefusedForThePasswordNotTheProgress()
    {
        using var broker = new TestMessageBroker();
        var loading = new ServerLoadProgress();
        loading.Report(30);
        using var cancellation = new CancellationTokenSource();
        using var server = CreateServer(new TestMessageBroker(), new ServerJoinAdmission(), cancellation, loading);

        RunLoopback(broker, server.OnConnectionRequest, "wrong", () => broker.GetMessagesFromType<SendPopupMessage>().Any());

        Assert.Equal(PasswordPopup, Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
        Assert.Empty(broker.GetMessagesFromType<ServerLoadProgressReceived>());
    }

    [Fact]
    public void LoadingServer_ClientShowsEachProgressAndRetriesUntilLoadingCompletes()
    {
        using var broker = new TestMessageBroker();
        var loading = new ServerLoadProgress();
        loading.Report(40);
        using var serverSession = new CancellationTokenSource();
        using var server = CreateServer(new TestMessageBroker(), new ServerJoinAdmission(), serverSession, loading);
        var serverListener = new EventBasedNetListener();
        serverListener.ConnectionRequestEvent += server.OnConnectionRequest;
        var serverTransport = new NetManager(serverListener);
        Assert.True(serverTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
        using var clientSession = new CancellationTokenSource();
        CoopClient? client = null;
        Action pumpServer = () =>
        {
            serverTransport.ManualUpdate(15);
            serverTransport.PollEvents();
        };

        try
        {
            client = StartClient(broker, serverTransport.LocalPort, clientSession);

            WaitUntil(pumpServer, () => ReceivedProgress(broker).Contains((byte)40));
            loading.Report(85);
            WaitUntil(pumpServer, () => ReceivedProgress(broker).Contains((byte)85));
            loading.Complete();
            WaitUntil(pumpServer, () => broker.GetMessagesFromType<NetworkConnected>().Any());
        }
        finally
        {
            client?.Dispose();
            serverTransport.Stop();
        }

        Assert.Equal(new byte[] { 40, 85 }, ReceivedProgress(broker).Distinct());
        Assert.Empty(broker.GetMessagesFromType<SendPopupMessage>());
        Assert.Empty(broker.GetMessagesFromType<EndCoopMode>());
        Assert.DoesNotContain(broker.GetMessagesFromType<ShowLocalizedInformation>(), message => message.Text.ToString() == RetryingNotice);
    }

    [Fact]
    public void FullServer_RefusesTheNextPlayerUntilSomeoneLeaves()
    {
        using var serverBroker = new TestMessageBroker();
        using var serverSession = new CancellationTokenSource();
        int port = FreeUdpPort();
        using var server = CreateServer(serverBroker, new ServerJoinAdmission(), serverSession, maxPlayers: 1, port: port);
        server.Start();
        Assert.Single(serverBroker.GetMessagesFromType<ServerListening>());

        using var firstBroker = new TestMessageBroker();
        using var firstSession = new CancellationTokenSource();
        using (StartClient(firstBroker, port, firstSession))
        {
            WaitUntil(() => firstBroker.GetMessagesFromType<NetworkConnected>().Any());

            using var refusedBroker = new TestMessageBroker();
            using var refusedSession = new CancellationTokenSource();
            using var refused = StartClient(refusedBroker, port, refusedSession);
            WaitUntil(() => refusedBroker.GetMessagesFromType<SendPopupMessage>().Any());

            Assert.Equal(FullPopup, Assert.Single(refusedBroker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
            Assert.Empty(refusedBroker.GetMessagesFromType<NetworkConnected>());
        }
        WaitUntil(() => serverBroker.GetMessagesFromType<PlayerDisconnected>().Any());

        using var nextBroker = new TestMessageBroker();
        using var nextSession = new CancellationTokenSource();
        using var next = StartClient(nextBroker, port, nextSession);
        WaitUntil(() => nextBroker.GetMessagesFromType<NetworkConnected>().Any());
    }

    // The external waker emits raw datagrams, so this pins the documented bytes against LiteNetLib's real client.
    [Fact]
    public void WakerDatagram_InTheDocumentedWireFormat_ShowsCappedProgressAndRetries()
    {
        using var broker = new TestMessageBroker();
        using var waker = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)waker.Client.LocalEndPoint!).Port;
        var progressPerAttempt = new Queue<byte>(new byte[] { 7, 250 });
        var answered = new Dictionary<long, byte>();
        using var clientSession = new CancellationTokenSource();
        CoopClient? client = null;
        Action answerConnectRequests = () =>
        {
            while (waker.Available > 0)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] request = waker.Receive(ref from);
                if ((request[0] & PacketPropertyMask) != ConnectRequestProperty || request.Length < ConnectTimeOffset + sizeof(long)) continue;

                // LiteNetLib resends a request with the same connect time, so answer each attempt once.
                long connectTime = BitConverter.ToInt64(request, ConnectTimeOffset);
                if (!answered.TryGetValue(connectTime, out byte progress))
                {
                    if (progressPerAttempt.Count == 0) continue;
                    progress = progressPerAttempt.Dequeue();
                    answered[connectTime] = progress;
                }

                byte[] reply = WakerReply(request, progress);
                waker.Send(reply, reply.Length, from);
            }
        };

        try
        {
            client = StartClient(broker, port, clientSession);

            WaitUntil(answerConnectRequests, () => ReceivedProgress(broker).Distinct().Count() == 2);
        }
        finally
        {
            client?.Dispose();
        }

        Assert.Equal(new byte[] { 7, 100 }, ReceivedProgress(broker).Distinct());
        Assert.Empty(broker.GetMessagesFromType<SendPopupMessage>());
        Assert.Empty(broker.GetMessagesFromType<EndCoopMode>());
    }

    [Fact]
    public void UnknownRejectCode_ShowsTheGenericPopup()
    {
        using var broker = new TestMessageBroker();
        RunLoopback(broker, request =>
        {
            var reason = new NetDataWriter();
            reason.Put((byte)200);
            request.Reject(reason);
        }, Password, () => broker.GetMessagesFromType<SendPopupMessage>().Any());

        Assert.Equal("The server rejected the connection.", Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
    }

    // A connection check that sends no usable join data, like the tools' Check server button (FF FF).
    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x01 })]
    [InlineData(new byte[] { 0x05, 0x00 })]
    [InlineData(new byte[] { 0xFF, 0xFF })]
    public void ShortJoinData_IsRejectedForThePasswordWithoutThrowing(byte[] connectData)
    {
        int testThread = Environment.CurrentManagedThreadId;
        var thrown = new ConcurrentQueue<Exception>();
        EventHandler<FirstChanceExceptionEventArgs> record = (_, args) =>
        {
            if (Environment.CurrentManagedThreadId == testThread) thrown.Enqueue(args.Exception);
        };

        using var cancellation = new CancellationTokenSource();
        using var server = CreateServer(new TestMessageBroker(), new ServerJoinAdmission(), cancellation);
        var serverListener = new EventBasedNetListener();
        serverListener.ConnectionRequestEvent += server.OnConnectionRequest;
        var clientListener = new EventBasedNetListener();
        byte? rejectCode = null;
        clientListener.PeerDisconnectedEvent += (_, info) =>
        {
            if (info.Reason == DisconnectReason.ConnectionRejected) rejectCode = info.AdditionalData.GetByte();
        };
        var serverTransport = new NetManager(serverListener);
        var clientTransport = new NetManager(clientListener);

        try
        {
            Assert.True(serverTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            Assert.True(clientTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            // Record only from the connect on: LiteNetLib's socket setup catches its own errors (IPv6 multicast
            // throws on the Linux CI runner), and only the join path matters here.
            AppDomain.CurrentDomain.FirstChanceException += record;
            var data = new NetDataWriter();
            data.Put(connectData);
            clientTransport.Connect(new IPEndPoint(IPAddress.Loopback, serverTransport.LocalPort), data);

            PumpUntil(serverTransport, clientTransport, cancellation.Token, () => rejectCode != null);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= record;
            clientTransport.Stop();
            serverTransport.Stop();
        }

        Assert.Equal((byte)ConnectionRejectCode.IncorrectPassword, rejectCode);
        Assert.Empty(thrown);
    }

    [Fact]
    public void TryAdmit_RegistersOnlyWhileJoinsAreOpen()
    {
        var admission = new ServerJoinAdmission();
        int registered = 0;

        Assert.True(admission.TryAdmit(() => registered++));
        admission.Close();
        Assert.False(admission.TryAdmit(() => registered++));
        admission.Open();
        Assert.True(admission.TryAdmit(() => registered++));

        Assert.Equal(2, registered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PeerAcceptedWhileOpen_RegisteringAfterTheShutdownEnded_IsDisconnectedBeforeItJoins(bool saved)
    {
        using var race = new RegistrationRace();
        race.ConnectAndHoldRegistration();

        race.ScheduleShutdownNow();
        Assert.Equal(ServerShutdownPhase.Saving, race.Coordinator.Phase);
        if (saved) race.CompleteSave();
        else race.ServerBroker.Publish(new object(), new GameSaveCompleted(SaveName, false));
        var ended = saved ? ServerShutdownPhase.Completed : ServerShutdownPhase.Failed;
        Assert.Equal(ended, race.Coordinator.Phase);

        race.Register();
        // Refused inside the registration call, before any pump.
        Assert.DoesNotContain("registered", race.ServerEvents);
        Assert.Empty(race.Connections.GetSnapshot());
        race.PumpUntil(() => race.ClientDisconnectReason != null);

        Assert.Equal(DisconnectReasons.ServerRestarting, race.ClientDisconnectReason);
        Assert.Equal(new[] { "save queued", "disconnected" }, race.ServerEvents);
        Assert.Empty(race.Connections.GetSnapshot());
        Assert.Equal(ended, race.Coordinator.Phase);
    }

    [Fact]
    public async Task RegistrationOverlappingJoinsClosing_IsDrainedBeforeTheSave()
    {
        using var race = new RegistrationRace();
        race.ConnectAndHoldRegistration();

        using var registering = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Action<MessagePayload<ConnectionStateChanged>> pause = _ =>
        {
            registering.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        race.ServerBroker.Subscribe(pause);

        Task registration;
        Task shutdown;
        try
        {
            // The connection logic enters its first state before it is added to the collection.
            registration = RunOnOwnThread(race.Register);
            Assert.True(registering.Wait(TimeSpan.FromSeconds(5)), "The registration never started.");
            shutdown = RunOnOwnThread(race.ScheduleShutdownNow);
            Assert.True(race.Admission.Closing.Wait(TimeSpan.FromSeconds(5)), "The shutdown never started closing joins.");

            await Task.WhenAny(shutdown, Task.Delay(300));
            Assert.False(shutdown.IsCompleted, "The shutdown got past join admission while a registration was still running.");
        }
        finally
        {
            release.Set();
        }
        await Task.WhenAll(registration, shutdown).WaitAsync(TimeSpan.FromSeconds(5));

        race.PumpUntil(() => race.ClientDisconnectReason != null && race.Connections.GetSnapshot().Count == 0);
        // Starts the save if the server only saw the disconnect during the pump.
        race.Coordinator.Tick();
        race.CompleteSave();

        Assert.Equal(ServerShutdownPhase.Completed, race.Coordinator.Phase);
        Assert.Equal(DisconnectReasons.ServerRestarting, race.ClientDisconnectReason);
        Assert.Equal(new[] { "registered", "disconnected", "save queued" }, race.ServerEvents);
        GC.KeepAlive(pause);
    }

    // A dedicated thread, so neither side of the race waits for a pool thread to start.
    private static Task RunOnOwnThread(Action action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static string ConnectAndReadPopup(bool joinsOpen, string suppliedPassword)
    {
        using var broker = new TestMessageBroker();
        RunLoopback(broker, joinsOpen, suppliedPassword, () => broker.GetMessagesFromType<SendPopupMessage>().Any());

        Assert.Empty(broker.GetMessagesFromType<NetworkConnected>());
        return Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString();
    }

    private static void RunLoopback(
        TestMessageBroker broker,
        bool joinsOpen,
        string suppliedPassword,
        Func<bool> complete,
        CancellationTokenSource? session = null,
        JoinIntent intent = JoinIntent.AutoConnect)
    {
        var admission = new ServerJoinAdmission();
        if (!joinsOpen) admission.Close();

        using var cancellation = new CancellationTokenSource();
        using var server = CreateServer(new TestMessageBroker(), admission, cancellation);

        RunLoopback(broker, server.OnConnectionRequest, suppliedPassword, complete, session, intent);
    }

    private static CoopServer CreateServer(TestMessageBroker broker, IServerJoinAdmission admission, CancellationTokenSource session,
        IServerLoadProgress? loadProgress = null, int? maxPlayers = null, int port = 0) => new CoopServer(
        CreateLoopbackConfig(port).Object,
        broker,
        Mock.Of<IPacketManager>(),
        Mock.Of<IMessagePacketHandler>(),
        Mock.Of<IConnectionMessageQueue>(),
        admission,
        loadProgress ?? new ServerLoadProgress(),
        new PeerTerminator(),
        Mock.Of<IControllerIdProvider>(),
        Mock.Of<IMissionManager>(),
        new Lazy<IOverloadedPeerManager>(() => Mock.Of<IOverloadedPeerManager>()),
        Mock.Of<IUnresponsiveBattleHostManager>(),
        Mock.Of<ISendCoalescer>(),
        new UdpBindDiagnostics(),
        Mock.Of<ICommonSerializer>(),
        Mock.Of<IReliableMessageBatcher<NetPeer>>(),
        session,
        Mock.Of<IModConfig>(config => config.Data == new ModConfigData { ModOptions = new ModOptionsData { MaxPlayers = maxPlayers } }));

    /// <summary>Connects a real client to a loopback server transport and pumps both until <paramref name="complete"/>.</summary>
    private static void RunLoopback(
        TestMessageBroker broker,
        Action<ConnectionRequest> onConnectionRequest,
        string suppliedPassword,
        Func<bool> complete,
        CancellationTokenSource? session = null,
        JoinIntent intent = JoinIntent.AutoConnect)
    {
        using var ownSession = new CancellationTokenSource();
        var cancellation = session ?? ownSession;
        using var client = new CoopClient(CreateConfig(suppliedPassword).Object, broker, Mock.Of<IPacketManager>(),
            Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
            Mock.Of<IReliableMessageBatcher<NetPeer>>(), cancellation,
            joinAttempt: JoinAttemptPresentation.For(intent));
        var serverListener = new EventBasedNetListener();
        serverListener.ConnectionRequestEvent += request => onConnectionRequest(request);
        var serverTransport = new NetManager(serverListener);
        var clientTransport = new NetManager(client);

        try
        {
            Assert.True(serverTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            Assert.True(clientTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            clientTransport.Connect(IPAddress.Loopback.ToString(), serverTransport.LocalPort, suppliedPassword);

            PumpUntil(serverTransport, clientTransport, cancellation.Token, complete);
        }
        finally
        {
            clientTransport.Stop();
            serverTransport.Stop();
        }
    }

    /// <summary>Starts a real client with its own poller, dialing loopback <paramref name="port"/> with the server password.</summary>
    private static CoopClient StartClient(TestMessageBroker broker, int port, CancellationTokenSource session)
    {
        var config = CreateLoopbackConfig(port);
        config.SetupGet(value => value.Address).Returns(IPAddress.Loopback.ToString());
        var client = new CoopClient(config.Object, broker, Mock.Of<IPacketManager>(),
            Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
            Mock.Of<IReliableMessageBatcher<NetPeer>>(), session);
        client.Start();
        return client;
    }

    // Builds the documented waker reply: a Disconnect echoing the request's connect time, then ServerLoading and progress.
    private static byte[] WakerReply(byte[] request, byte progress)
    {
        byte[] reply = new byte[WakerReplyLength];
        reply[0] = (byte)((request[0] & ConnectionNumberMask) | DisconnectProperty);
        Buffer.BlockCopy(request, ConnectTimeOffset, reply, 1, sizeof(long));
        reply[9] = (byte)ConnectionRejectCode.ServerLoading;
        reply[10] = progress;
        return reply;
    }

    // Collects the load progress values the client has published, in arrival order.
    private static byte[] ReceivedProgress(TestMessageBroker broker) =>
        broker.GetMessagesFromType<ServerLoadProgressReceived>().Select(message => message.Progress).ToArray();

    // For servers and clients that run their own pollers.
    private static void WaitUntil(Func<bool> complete) => WaitUntil(() => { }, complete);

    // Pumps the network until the condition holds or 10 seconds pass.
    private static void WaitUntil(Action pump, Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            pump();
            Thread.Sleep(1);
        }

        Assert.True(complete(), "The loopback connection did not reach the expected state in time.");
    }

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private static Mock<INetworkConfig> CreateLoopbackConfig(int port)
    {
        var config = CreateConfig(Password);
        config.SetupGet(value => value.Port).Returns(port);
        config.SetupGet(value => value.BindAddressIPv4).Returns(IPAddress.Loopback);
        config.SetupGet(value => value.BindAddressIPv6).Returns(IPAddress.IPv6Loopback);
        return config;
    }

    private static Mock<INetworkConfig> CreateConfig(string? token)
    {
        var config = new Mock<INetworkConfig>();
        config.SetupGet(value => value.Token).Returns(token!);
        config.SetupGet(value => value.DisconnectTimeout).Returns(TimeSpan.FromSeconds(5));
        config.SetupGet(value => value.UpdateTime).Returns(TimeSpan.FromMilliseconds(15));
        config.SetupGet(value => value.NetworkPollInterval).Returns(TimeSpan.FromMilliseconds(25));
        return config;
    }

    private static void PumpUntil(NetManager server, NetManager client, CancellationToken session, Func<bool> complete)
    {
        // The client publishes the reject popup through the test game-loop pump.
        WaitUntil(() =>
        {
            server.ManualUpdate(15);
            client.ManualUpdate(15);
            server.PollEvents();
            // Polled inside the session like CoopNetworkBase's poller.
            using (GameThread.ActivateCancellation(session))
            {
                client.PollEvents();
            }
        }, complete);
    }

    /// <summary>
    /// A real server and client over loopback where the test decides when the accepted peer registers,
    /// with a real <see cref="ConnectionCollection"/> and shutdown coordinator behind the server.
    /// </summary>
    private sealed class RegistrationRace : IDisposable
    {
        public readonly TestMessageBroker ServerBroker = new TestMessageBroker();
        public readonly SignallingJoinAdmission Admission = new SignallingJoinAdmission();
        public readonly ConnectionCollection Connections;
        public readonly ServerShutdownCoordinator Coordinator;
        public readonly ConcurrentQueue<string> ServerEvents = new ConcurrentQueue<string>();

        private readonly TestMessageBroker clientBroker = new TestMessageBroker();
        private readonly CancellationTokenSource serverSession = new CancellationTokenSource();
        private readonly CancellationTokenSource clientSession = new CancellationTokenSource();
        private readonly CoopServer server;
        private readonly CoopClient client;
        private readonly NetManager serverTransport;
        private readonly NetManager clientTransport;
        private readonly Action<MessagePayload<PlayerConnected>> recordRegistration;
        private NetPeer? acceptedPeer;

        public RegistrationRace()
        {
            server = CreateServer(ServerBroker, Admission, serverSession);
            Connections = new ConnectionCollection(ServerBroker, CreateConnectionContext(ServerBroker));
            // Subscribed after the collection, so it runs once the peer is in it.
            recordRegistration = _ => ServerEvents.Enqueue("registered");
            ServerBroker.Subscribe(recordRegistration);

            var saves = new Mock<ISaveInterface>();
            saves.SetupGet(value => value.CanQueueSave).Returns(true);
            saves.Setup(value => value.TryQueueSave(It.IsAny<string>()))
                .Callback(() => ServerEvents.Enqueue("save queued"))
                .Returns(true);
            Coordinator = new ServerShutdownCoordinator(
                ServerBroker,
                Mock.Of<INetwork>(),
                Connections,
                new PeerTerminator(),
                Admission,
                saves.Object,
                Mock.Of<IMissionManager>(),
                () => DateTime.UtcNow,
                _ => Mock.Of<IDisposable>(),
                action => action());

            // LiteNetLib reports the accepted peer here, and the test decides when the server registers it.
            var serverListener = new EventBasedNetListener();
            serverListener.ConnectionRequestEvent += server.OnConnectionRequest;
            serverListener.PeerConnectedEvent += peer => acceptedPeer = peer;
            serverListener.PeerDisconnectedEvent += (peer, info) =>
            {
                ServerEvents.Enqueue("disconnected");
                server.OnPeerDisconnected(peer, info);
            };
            serverTransport = new NetManager(serverListener);

            client = new CoopClient(CreateConfig(null).Object, clientBroker, Mock.Of<IPacketManager>(),
                Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
                Mock.Of<IReliableMessageBatcher<NetPeer>>(), clientSession);
            clientTransport = new NetManager(client);
        }

        public string? ClientDisconnectReason =>
            clientBroker.GetMessagesFromType<NetworkDisconnected>().SingleOrDefault()?.ServerReason;

        /// <summary>Connects until the server has accepted the request, without registering the peer.</summary>
        public void ConnectAndHoldRegistration()
        {
            Assert.True(serverTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            Assert.True(clientTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            clientTransport.Connect(IPAddress.Loopback.ToString(), serverTransport.LocalPort, Password);

            PumpUntil(() => acceptedPeer != null && clientBroker.GetMessagesFromType<NetworkConnected>().Any());
            Assert.Empty(ServerBroker.GetMessagesFromType<PlayerConnected>());
        }

        public void Register() => server.OnPeerConnected(acceptedPeer!);

        public void ScheduleShutdownNow()
        {
            Assert.True(Coordinator.TrySchedule(0, SaveName, out string result), result);
        }

        public void CompleteSave()
        {
            ServerBroker.Publish(new object(), new CoopSessionWritten(SaveName, true));
            ServerBroker.Publish(new object(), new GameSaveCompleted(SaveName, true));
        }

        public void PumpUntil(Func<bool> complete) =>
            ServerJoinAdmissionTests.PumpUntil(serverTransport, clientTransport, clientSession.Token, complete);

        public void Dispose()
        {
            Coordinator.Dispose();
            Connections.Dispose();
            clientTransport.Stop();
            serverTransport.Stop();
            client.Dispose();
            server.Dispose();
            clientSession.Dispose();
            serverSession.Dispose();
            Admission.Dispose();
        }

        private static ConnectionContext CreateConnectionContext(TestMessageBroker broker) => new ConnectionContext(
            broker,
            Mock.Of<INetwork>(),
            Mock.Of<IModuleValidator>(),
            Mock.Of<IModuleInfoProvider>(),
            Mock.Of<IModuleNameProvider>(),
            Mock.Of<IPlayerManager>(),
            Mock.Of<IPlayerPartyRestorer>(),
            Mock.Of<IPlayerCreationRollback>(),
            Mock.Of<IObjectManager>(),
            Mock.Of<IHeroInterface>(),
            () => Mock.Of<IJoinSaveTransfer>(),
            Mock.Of<IConnectionMessageQueue>(),
            Mock.Of<ISendCoalescer>(),
            Mock.Of<IExistingPlayerSender>(),
            Mock.Of<ISteamBanList>(),
            Mock.Of<IJoinCampaignBaselineSender>(),
            Mock.Of<IJoinCampaignKingdomBaseLineSender>(),
            Mock.Of<IJoinValidationDenialLog>(),
            Mock.Of<IAdvancedStartInterface>(),
            new PeerTerminator());
    }

    /// <summary>The real join admission, which also signals once a shutdown has started closing it.</summary>
    private sealed class SignallingJoinAdmission : IServerJoinAdmission, IDisposable
    {
        public readonly ManualResetEventSlim Closing = new ManualResetEventSlim();

        private readonly ServerJoinAdmission admission = new ServerJoinAdmission();

        public bool IsOpen => admission.IsOpen;

        public bool IsEmptyStopPending => admission.IsEmptyStopPending;

        public void Open() => admission.Open();

        public void Close()
        {
            Closing.Set();
            admission.Close();
        }

        public bool TryAdmit(Action register) => admission.TryAdmit(register);

        public bool TryCloseForEmptyStop(out IDisposable emptyStopHold) => admission.TryCloseForEmptyStop(out emptyStopHold);

        public void Dispose() => Closing.Dispose();
    }
}
