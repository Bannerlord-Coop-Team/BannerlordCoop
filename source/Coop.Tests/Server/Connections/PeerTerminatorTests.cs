using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Connection.Handlers;
using Coop.Core.Common;
using Coop.Core.Common.Network;
using Coop.Core.Server.Connections;
using Coop.Tests.Extensions;
using GameInterface.Services.GameState.Interfaces;
using LiteNetLib;
using Moq;
using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using Xunit;

namespace Coop.Tests.Server.Connections;

/// <summary>Verifies that server join failures reach the client disconnect popup over the transport.</summary>
public class PeerTerminatorTests
{
    private static readonly DisconnectReasonFormat ReasonFormat = new DisconnectReasonFormat();

    [Theory]
    [InlineData(
        "JoinReplayAppliedTimeout",
        "Joining the campaign timed out while synchronizing.\n" +
        "The server stopped this join to keep the campaign responsive. Please try again.")]
    [InlineData(
        "JoinBaselineLimit",
        "Joining the campaign failed because it could not be synchronized after repeated attempts.\n" +
        "Make sure your mods and save match the server's, then try again.")]
    [InlineData(
        "JoinReplayQueueLimit",
        "Joining the campaign stopped because its synchronization queue exceeded the safety limit.\n" +
        "Please try again.")]
    [InlineData(
        "JoinCampaignEntryTimeout",
        "Joining the campaign timed out while loading the transferred save.\n" +
        "The server stopped this join to keep the campaign responsive. Please try again.")]
    [InlineData(
        "ServerRestarting",
        "The server is restarting. Try again in a few minutes.")]
    [InlineData(
        "PlayerBlacklisted",
        "You are banned from this server.")]
    [InlineData(
        "NotWhitelisted",
        "This server only lets in players on its whitelist.\n" +
        "Ask the server owner to add you.")]
    [InlineData(
        "AccessListUnreadable",
        "The server's player list can't be read right now.\n" +
        "Ask the server owner.")]
    [InlineData(
        "PlayerKicked",
        "You were kicked from this server.")]
    public void Disconnect_DeliversReasonThroughClientBeforeFinalizing(
        string code,
        string expectedMessage)
    {
        RunDisconnect(peer => new PeerTerminator().Disconnect(peer, code), code, expectedMessage);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 20 })]
    [InlineData(new byte[] { 20, 0, 1 })]
    [InlineData(new byte[] { 3, 0, 0xFF, 0xFE })] // length prefix 3 (2 bytes), invalid UTF-8
    public void Disconnect_MissingOrMalformedReasonUsesGenericPopup(byte[] data)
    {
        RunDisconnect(peer => peer.Disconnect(data), null, "You have been Disconnected");
    }

    // A ban's or kick's reason shows below the translated sentence, braces as parentheses. Only the first colon ends
    // the code, so a reason keeps its own.
    [Theory]
    [InlineData("PlayerBlacklisted:Spamming chat", "You are banned from this server.\nReason: Spamming chat")]
    [InlineData("PlayerBlacklisted:Said {NAME}", "You are banned from this server.\nReason: Said (NAME)")]
    [InlineData("PlayerBlacklisted:Chat: repeated spam", "You are banned from this server.\nReason: Chat: repeated spam")]
    [InlineData("PlayerKicked:AFK", "You were kicked from this server.\nReason: AFK")]
    public void Disconnect_CodeWithAReason_ShowsTheReasonBelowTheSentence(string reason, string expectedMessage)
    {
        RunDisconnect(peer => new PeerTerminator().Disconnect(peer, reason), reason, expectedMessage);
    }

    // The longest reason, in characters that take three bytes each, still fits what the client reads.
    [Fact]
    public void Disconnect_LongestBanReason_ArrivesWhole()
    {
        var detail = new string('村', DisconnectReasons.MaxDetailLength);
        string reason = ReasonFormat.WithDetail(DisconnectReasons.PlayerBlacklisted, detail + "cut");

        RunDisconnect(peer => new PeerTerminator().Disconnect(peer, reason),
            "PlayerBlacklisted:" + detail, "You are banned from this server.\nReason: " + detail);
    }

    // The emoji is a surrogate pair. A cut that would end on its first half drops the whole emoji instead.
    [Theory]
    [InlineData(98, 100)]
    [InlineData(99, 99)]
    public void WithDetail_CutsAnOverlongReasonWithoutSplittingACharacter(int lettersBeforeEmoji, int keptLength)
    {
        string detail = new string('x', lettersBeforeEmoji) + "😀" + "tail";

        string reason = ReasonFormat.WithDetail(DisconnectReasons.PlayerBlacklisted, detail);

        Assert.Equal(DisconnectReasons.PlayerBlacklisted, ReasonFormat.ReadCode(reason, out string? read));
        Assert.Equal(detail.Substring(0, keptLength), read);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithDetail_NoReason_SendsTheCodeAlone(string? detail)
    {
        Assert.Equal(DisconnectReasons.PlayerBlacklisted, ReasonFormat.WithDetail(DisconnectReasons.PlayerBlacklisted, detail));
    }

    [Fact]
    public void Disconnect_UnknownReasonUsesGenericPopup()
    {
        RunDisconnect(peer => new PeerTerminator().Disconnect(peer, "UnknownReason"),
            "UnknownReason", "You have been Disconnected");
    }

    // A reason over the client's read limit arrives empty, so the longest message has to make it across.
    [Fact]
    public void DisconnectWithMessage_LongestMessage_IsShownAsWritten()
    {
        var message = new string('x', PeerTerminator.MaxMessageLength);

        RunDisconnect(peer => new PeerTerminator().DisconnectWithMessage(peer, message),
            PeerTerminator.ToReason(message), message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void TryReadMessage_ReadsWhatToReasonWroteCutToFit(int overflow)
    {
        var sent = new string('x', PeerTerminator.MaxMessageLength + overflow);

        Assert.True(PeerTerminator.TryReadMessage(PeerTerminator.ToReason(sent), out var read));
        Assert.Equal(new string('x', PeerTerminator.MaxMessageLength), read);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ServerRestarting")]
    public void TryReadMessage_ReasonIsNotAMessage_ReturnsFalse(string? reason)
    {
        Assert.False(PeerTerminator.TryReadMessage(reason, out _));
    }

    /// <summary>Connects a real client over loopback, runs <paramref name="disconnect"/> on the server peer and checks what the client reports.</summary>
    private static void RunDisconnect(Action<NetPeer> disconnect, string? expectedReason, string expectedMessage)
    {
        using var broker = new TestMessageBroker();
        var gameState = new Mock<IGameStateInterface>(MockBehavior.Strict);
        var finalizer = new Mock<ICoopFinalizer>(MockBehavior.Strict);
        var sequence = new MockSequence();
        finalizer.InSequence(sequence).Setup(value => value.SetCloseText(TextArg.Rendered(expectedMessage)));
        gameState.InSequence(sequence).Setup(value => value.GoToMainMenu());
        finalizer.InSequence(sequence).Setup(value => value.Finalize(TextArg.Rendered(expectedMessage)));
        using var handler = new DisconnectHandler(broker, finalizer.Object, gameState.Object, ReasonFormat);

        var config = new Mock<INetworkConfig>();
        config.SetupGet(value => value.DisconnectTimeout).Returns(TimeSpan.FromSeconds(5));
        config.SetupGet(value => value.UpdateTime).Returns(TimeSpan.FromMilliseconds(15));
        config.SetupGet(value => value.NetworkPollInterval).Returns(TimeSpan.FromMilliseconds(25));
        using var cancellation = new CancellationTokenSource();
        using var client = new CoopClient(config.Object, broker, Mock.Of<IPacketManager>(),
            Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
            Mock.Of<IReliableMessageBatcher<NetPeer>>(), cancellation);
        var serverListener = new EventBasedNetListener();
        serverListener.ConnectionRequestEvent += request => request.AcceptIfKey("join-disconnect-test");
        NetPeer? serverPeer = null;
        serverListener.PeerConnectedEvent += peer => serverPeer = peer;
        var serverTransport = new NetManager(serverListener);
        var clientTransport = new NetManager(client) { AutoRecycle = true };

        try
        {
            Assert.True(serverTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            Assert.True(clientTransport.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
            clientTransport.Connect(IPAddress.Loopback.ToString(), serverTransport.LocalPort, "join-disconnect-test");
            PumpUntil(serverTransport, clientTransport, () =>
                serverPeer != null && broker.GetMessagesFromType<NetworkConnected>().Any());

            disconnect(serverPeer!);

            PumpUntil(serverTransport, clientTransport, () =>
                broker.GetMessagesFromType<NetworkDisconnected>().Any());
            var disconnected = Assert.Single(broker.GetMessagesFromType<NetworkDisconnected>());
            Assert.Equal(DisconnectReason.RemoteConnectionClose, disconnected.DisconnectInfo.Reason);
            Assert.Equal(expectedReason, disconnected.ServerReason);
            gameState.Verify(value => value.GoToMainMenu(), Times.Once);
            finalizer.Verify(value => value.Finalize(TextArg.Rendered(expectedMessage)), Times.Once);
        }
        finally
        {
            clientTransport.Stop();
            serverTransport.Stop();
        }
    }

    private static void PumpUntil(NetManager server, NetManager client, Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            server.ManualUpdate(15);
            client.ManualUpdate(15);
            server.PollEvents();
            client.PollEvents();
            Thread.Sleep(1);
        }

        Assert.True(complete(), "The bounded loopback join disconnect did not finish.");
    }
}
