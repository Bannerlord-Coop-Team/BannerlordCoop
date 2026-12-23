using Common;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Session;
using Coop.Core.Common.Services.Connection.Messages;
using GameInterface.Services.GameDebug.Messages;
using LiteNetLib;
using Moq;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Coop.Tests.Client.Services.Session;

/// <summary>Joins loopback servers with a real client against a fake rental API.</summary>
public class RentedServerJoinTests : IDisposable
{
    private const string ServerGuid = "5e3b8a52-6f0c-4d0e-9b0a-0f6f5a1c2d3e";
    private const string RentedAddress = ServerGuid + ".bannerlordcoop.com";
    private const string Password = "rented-server-test";
    // Nothing listens on the discard port.
    private const int SilentPort = 9;

    private readonly TestMessageBroker broker = new TestMessageBroker();
    private readonly CancellationTokenSource session = new CancellationTokenSource();
    private readonly EventBasedNetListener serverListener = new EventBasedNetListener();
    private readonly NetManager server;
    private bool isWaking;
    private bool hostNamesResolve = true;
    private CoopClient? client;

    public RentedServerJoinTests()
    {
        server = new NetManager(serverListener);
        Assert.True(server.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
        serverListener.ConnectionRequestEvent += AnswerJoin;
    }

    public void Dispose()
    {
        client?.Dispose();
        server.Stop();
        session.Dispose();
        broker.Dispose();
    }

    [Fact]
    public void SleepingServer_IsWokenAndJoinedAtItsNewPort()
    {
        isWaking = true;
        var api = new FakeRentalApi(HttpStatusCode.Accepted, Located("WAKING", server.LocalPort));

        Join(RentedAddress, SilentPort, api);
        WaitUntil(() => broker.GetMessagesFromType<ServerLoadProgressReceived>().Any());
        isWaking = false;
        WaitUntil(IsConnected);

        Assert.Equal($"POST http://rental.test/v2/servers/{ServerGuid}/connect", Assert.Single(api.Requests));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("play.bannerlordcoop.com")]
    [InlineData(ServerGuid + ".example.com")]
    public void OrdinaryAddress_IsJoinedWithoutARequest(string address)
    {
        var api = new FakeRentalApi(HttpStatusCode.OK, Located("READY", SilentPort));

        Join(address, server.LocalPort, api);
        WaitUntil(IsConnected);

        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"error_code\":\"NOT_FOUND\"}")]
    [InlineData(HttpStatusCode.BadGateway, "<html>no JSON</html>")]
    [InlineData(null, "unreachable")]
    public void ServerTheApiCannotLocate_IsJoinedAtTheEnteredAddress(HttpStatusCode? status, string body)
    {
        var api = new FakeRentalApi(status, body);

        Join(RentedAddress, server.LocalPort, api);
        WaitUntil(IsConnected);

        Assert.Single(api.Requests);
    }

    [Fact]
    public void UnreachableApiAndNoDnsName_EndsTheJoinWithAMessage()
    {
        hostNamesResolve = false;

        Join(RentedAddress, server.LocalPort, new FakeRentalApi(null, "unreachable"));
        WaitUntil(HasEnded);

        Assert.StartsWith("ERROR: The connection address could not be resolved",
            Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
    }

    [Theory]
    [InlineData(403, "GRACE_SUSPENDED", "This server is suspended because its owner's membership has ended. It can be joined again once the membership is renewed.")]
    [InlineData(503, "NO_CAPACITY", "There is no free place to start this server right now. Try again in a few minutes.")]
    [InlineData(422, "NO_RESTORE_POINT", "This server cannot start because it has no backup to restore. Its owner should contact support.")]
    [InlineData(429, "RATE_LIMITED", "Too many join attempts. Wait a minute, then try again.")]
    public void RefusedJoin_ShowsTheReasonAndEnds(int status, string errorCode, string expected)
    {
        var api = new FakeRentalApi((HttpStatusCode)status, $"{{\"error_code\":\"{errorCode}\"}}");

        Join(RentedAddress, server.LocalPort, api);
        WaitUntil(HasEnded);

        Assert.Equal(expected, Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
        Assert.False(IsConnected());
    }

    // Takes about 20 seconds, because LiteNetLib needs 5 to give up on each silent dial.
    [Fact]
    public void ServerThatNeverWakes_IsLocatedAgainThenGivenUp()
    {
        var api = new FakeRentalApi(HttpStatusCode.Accepted, Located("WAKING", SilentPort));

        Join(RentedAddress, SilentPort, api);
        WaitUntil(HasEnded, timeoutSeconds: 60);

        Assert.Equal(3, api.Requests.Count);
        Assert.Equal("The server did not answer. It may have failed to wake up. Try joining again in a few minutes.",
            Assert.Single(broker.GetMessagesFromType<SendPopupMessage>()).Text.ToString());
    }

    [Fact]
    public void CancelWhileTheApiIsAsked_StopsTheRequestAtOnce()
    {
        var api = new FakeRentalApi(HttpStatusCode.OK, Located("READY", server.LocalPort)) { Hangs = true };
        Join(RentedAddress, server.LocalPort, api);
        WaitUntil(() => !api.Requests.IsEmpty);

        // What ending the session does when the player cancels.
        var teardown = Stopwatch.StartNew();
        client!.Dispose();

        Assert.True(teardown.Elapsed < TimeSpan.FromSeconds(3), $"The teardown took {teardown.Elapsed}.");
        Assert.True(api.LastCancellation.IsCancellationRequested);
        Assert.Empty(broker.GetMessagesFromType<SendPopupMessage>());
    }

    // Reports its progress like the waker while it wakes, then checks the password.
    private void AnswerJoin(ConnectionRequest request)
    {
        if (isWaking) request.Reject(new[] { (byte)ConnectionRejectCode.ServerLoading, (byte)40 });
        else request.AcceptIfKey(Password);
    }

    private void Join(string address, int port, FakeRentalApi api)
    {
        var config = new Mock<INetworkConfig>();
        config.SetupGet(value => value.Address).Returns(address);
        config.SetupGet(value => value.Port).Returns(port);
        config.SetupGet(value => value.Token).Returns(Password);
        config.SetupGet(value => value.BindAddressIPv4).Returns(IPAddress.Loopback);
        config.SetupGet(value => value.BindAddressIPv6).Returns(IPAddress.IPv6Loopback);
        config.SetupGet(value => value.DisconnectTimeout).Returns(TimeSpan.FromSeconds(5));
        config.SetupGet(value => value.UpdateTime).Returns(TimeSpan.FromMilliseconds(15));
        config.SetupGet(value => value.NetworkPollInterval).Returns(TimeSpan.FromMilliseconds(25));
        client = new FakeDnsClient(config.Object, broker, session,
            new RentedServerLocator(new HttpClient(api), "http://rental.test"), hostNamesResolve);
        client.Start();
    }

    private static string Located(string status, int port) =>
        $"{{\"status\":\"{status}\",\"host\":\"127.0.0.1\",\"external_port\":{port},\"percent\":0}}";

    private bool IsConnected() => broker.GetMessagesFromType<NetworkConnected>().Any();

    private bool HasEnded() => broker.GetMessagesFromType<EndCoopMode>().Any();

    // Pumps the loopback server until the condition holds.
    private void WaitUntil(Func<bool> complete, int timeoutSeconds = 10)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
        {
            server.ManualUpdate(15);
            server.PollEvents();
            Thread.Sleep(1);
        }

        Assert.True(complete(), "The join did not reach the expected state in time.");
    }

    /// <summary>The real client with every host name resolving to loopback, or to nothing.</summary>
    private sealed class FakeDnsClient : CoopClient
    {
        private readonly bool hostNamesResolve;

        public FakeDnsClient(INetworkConfig config, TestMessageBroker broker, CancellationTokenSource session,
            IRentedServerLocator locator, bool hostNamesResolve)
            : base(config, broker, Mock.Of<IPacketManager>(), Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
                Mock.Of<IReliableMessageBatcher<NetPeer>>(), session, locator)
        {
            this.hostNamesResolve = hostNamesResolve;
        }

        protected override IPAddress[] LookUpHost(string host) =>
            hostNamesResolve ? new[] { IPAddress.Loopback } : throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Answers every request alike, or fails like an unreachable host when it has no status.</summary>
    private sealed class FakeRentalApi : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();
        private readonly HttpStatusCode? status;
        private readonly string body;

        public bool Hangs { get; set; }
        public CancellationToken LastCancellation { get; private set; }

        public FakeRentalApi(HttpStatusCode? status, string body)
        {
            this.status = status;
            this.body = body;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastCancellation = cancellationToken;
            Requests.Enqueue($"{request.Method} {request.RequestUri}");
            if (Hangs) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (status == null) throw new HttpRequestException(body);

            return new HttpResponseMessage(status.Value) { Content = new StringContent(body) };
        }
    }
}
