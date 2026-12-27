using Common;
using Common.Network;
using Common.Network.Messages;
using Common.Network.Session;
using Common.Tests.Utils;
using Coop.Core.Common.Session;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using Coop.Tests.Mocks;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using Xunit;

namespace Coop.Tests.Server.Services.Instances;

public class ServerMissionMembershipHandlerTests
{
    private const string InstanceId = "battle-1";
    private static readonly IBattleHostRetentionPolicy LandPolicy = Mock.Of<IBattleHostRetentionPolicy>();
    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    [Fact]
    public void MissionEntered_FansOutTheOppositePeersTunnelSteamId()
    {
        RunWithManagedServer(ownerProcessId: 42, () =>
        {
            var newcomerEndpoint = new IPEndPoint(IPAddress.Loopback, 51001);
            var existingEndpoint = new IPEndPoint(IPAddress.Loopback, 51002);
            var newcomer = CreatePeer(newcomerEndpoint, 1);
            var existing = CreatePeer(existingEndpoint, 2);

            var tunnelHost = new Mock<ISessionTunnelIdentityResolver>();
            MapSteamId(tunnelHost, newcomerEndpoint, 9001);
            MapSteamId(tunnelHost, existingEndpoint, 9002);

            var network = PublishEntry(
                newcomer, "1111", existing, "2222", tunnelHost.Object);

            var sentToExisting = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(existing));
            Assert.Equal("1111", sentToExisting.ControllerId);
            Assert.Equal(9001UL, sentToExisting.SteamId);
            Assert.NotEqual(Guid.Empty, sentToExisting.PeerCredential);

            var sentToNewcomer = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(newcomer));
            Assert.Equal("2222", sentToNewcomer.ControllerId);
            Assert.Equal(9002UL, sentToNewcomer.SteamId);
            Assert.NotEqual(Guid.Empty, sentToNewcomer.PeerCredential);

            var issued = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionCredentialIssued>(newcomer));
            Assert.Equal(sentToExisting.PeerCredential, issued.PeerCredential);
            Assert.NotEqual(sentToNewcomer.PeerCredential, issued.PeerCredential);
        });
    }

    [Fact]
    public void MissionEntered_ManagedDirectLoopbackHostFallsBackToNumericControllerId()
    {
        RunWithManagedServer(ownerProcessId: 42, () =>
        {
            const string hostControllerId = "76561198000000042";
            var hostEndpoint = new IPEndPoint(IPAddress.Loopback, 51003);
            var tunneledEndpoint = new IPEndPoint(IPAddress.Loopback, 51004);
            var host = CreatePeer(hostEndpoint, 3);
            var tunneledPeer = CreatePeer(tunneledEndpoint, 4);

            var tunnelHost = new Mock<ISessionTunnelIdentityResolver>();
            MapSteamId(tunnelHost, tunneledEndpoint, 9004);

            var network = PublishEntry(
                host, hostControllerId, tunneledPeer, "remote", tunnelHost.Object);

            var sentToRemote = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(tunneledPeer));
            Assert.Equal(76561198000000042UL, sentToRemote.SteamId);

            var sentToHost = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(host));
            Assert.Equal(9004UL, sentToHost.SteamId);
        });
    }

    [Theory]
    [InlineData(0, "127.0.0.1")]
    [InlineData(42, "203.0.113.10")]
    public void MissionEntered_UnmappedNonHostPeerKeepsRelayFallback(int ownerProcessId, string address)
    {
        RunWithManagedServer(ownerProcessId, () =>
        {
            var newcomer = CreatePeer(new IPEndPoint(IPAddress.Parse(address), 51005), 5);
            var existing = CreatePeer(new IPEndPoint(IPAddress.Parse("203.0.113.11"), 51006), 6);
            var tunnelHost = new Mock<ISessionTunnelIdentityResolver>();

            var network = PublishEntry(
                newcomer, "76561198000000042", existing, "existing", tunnelHost.Object);

            var sentToExisting = Assert.Single(
                network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(existing));
            Assert.Equal(0UL, sentToExisting.SteamId);
        });
    }

    [Fact]
    public void MissionEntered_PublishesPostMembershipFirstMemberState()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51007), 7);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "first");
        var entry = new MissionEntryResult(
            "first",
            InstanceId,
            MissionEntryStatus.Entered,
            Guid.NewGuid(),
            Array.Empty<(string, NetPeer, Guid)>(),
            Array.Empty<MissionDeparture>(),
            isFirstMember: true);
        missionManager
            .Setup(manager => manager.TryEnterMission(
                peer, "first", InstanceId, out entry))
            .Returns(true);
        MissionMemberEntered? entered = null;
        messageBroker.Subscribe<MissionMemberEntered>(payload => entered = payload.What);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("first", InstanceId, 0));
        DrainGameThread();

        Assert.True(entered.HasValue);
        Assert.True(entered.Value.IsFirstMember);
    }

    // The player is in the mission by then, so the battle must take their claim back even when they get no credential.
    [Fact]
    public void MissionEntered_CredentialSendFails_StillPublishesTheEntry()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51009), 9);
        var messageBroker = new TestMessageBroker();
        var playerManager = CreatePlayerManager(peer, "first");
        var network = new TestNetwork();
        network.OnMessageSent = (_, message) =>
        {
            if (message is NetworkMissionCredentialIssued)
                throw new InvalidOperationException("send failed");
        };
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, new MissionManager(playerManager.Object), network, playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("first", InstanceId, 0));
        DrainGameThread();

        Assert.Single(network.GetPeerMessagesFromType<NetworkMissionCredentialIssued>(peer));
        var entered = Assert.Single(messageBroker.Messages.GetMessages<MissionMemberEntered>());
        Assert.Equal("first", entered.ControllerId);
        Assert.Equal(InstanceId, entered.InstanceId);
    }

    // The player moves on to another mission, and one of the two they left behind can't be told.
    [Fact]
    public void MissionEntered_DepartureSendFails_StillTellsTheOthers()
    {
        const string previousInstanceId = "battle-0";
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51019), 19);
        var unreachable = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51020), 20);
        var teammate = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51021), 21);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        var entry = new MissionEntryResult(
            "current",
            InstanceId,
            MissionEntryStatus.Entered,
            Guid.NewGuid(),
            Array.Empty<(string, NetPeer, Guid)>(),
            new[]
            {
                new MissionDeparture("current", previousInstanceId, new[] { ("unreachable", unreachable), ("teammate", teammate) }),
            },
            isFirstMember: true);
        missionManager
            .Setup(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry))
            .Returns(true);
        var network = new TestNetwork();
        network.OnMessageSent = (receiver, _) =>
        {
            if (receiver == unreachable)
                throw new InvalidOperationException("send failed");
        };
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, network, playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("current", InstanceId, 0));
        DrainGameThread();

        Assert.Single(network.GetPeerMessagesFromType<MissionPeerLeft>(unreachable));
        Assert.Single(network.GetPeerMessagesFromType<MissionPeerLeft>(teammate));
        Assert.Equal(previousInstanceId, Assert.Single(messageBroker.Messages.GetMessages<MissionMemberDeparted>()).InstanceId);
        Assert.Equal(InstanceId, Assert.Single(messageBroker.Messages.GetMessages<MissionMemberEntered>()).InstanceId);
    }

    [Fact]
    public void MissionEntered_UsesCurrentPeerIdentityInsteadOfPayloadController()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51008), 8);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        var entry = new MissionEntryResult(
            "current",
            InstanceId,
            MissionEntryStatus.Entered,
            Guid.NewGuid(),
            Array.Empty<(string, NetPeer, Guid)>(),
            Array.Empty<MissionDeparture>(),
            isFirstMember: true);
        missionManager
            .Setup(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry))
            .Returns(true);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("stale", InstanceId, 0));
        DrainGameThread();

        missionManager.Verify(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry), Times.Once);
    }

    [Fact]
    public void MissionEntered_SendsOneBarrierEchoingItsGenerationBeforeAdmission()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51018), 18);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        var network = new TestNetwork();
        var entry = new MissionEntryResult(
            "current",
            InstanceId,
            MissionEntryStatus.Reconnected,
            Guid.NewGuid(),
            Array.Empty<(string, NetPeer, Guid)>(),
            Array.Empty<MissionDeparture>(),
            isFirstMember: false);
        int barriersAtAdmission = -1;
        missionManager
            .Setup(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry))
            .Callback(() => barriersAtAdmission = network.ImmediateSends.Count(send => send.Payload is RelayPacket))
            .Returns(true);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, network, playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("current", InstanceId, 3));
        DrainGameThread();

        // Relays forward on the Poller thread, so one reaching a reconnect's new route must find the barrier ahead of it.
        Assert.Equal(1, barriersAtAdmission);
        var barrier = Assert.Single(network.GetPeerPacketsFromType<RelayPacket>(peer));
        Assert.True(barrier.IsEntryBarrier);
        Assert.Equal(InstanceId, barrier.InstanceId);
        Assert.Equal(3, barrier.Generation);
    }

    [Fact]
    public void MissionEntered_ReconnectPublishesCompletionResetEvent()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51013), 13);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        var entry = new MissionEntryResult(
            "current",
            InstanceId,
            MissionEntryStatus.Reconnected,
            Guid.NewGuid(),
            Array.Empty<(string, NetPeer, Guid)>(),
            Array.Empty<MissionDeparture>(),
            isFirstMember: false);
        missionManager
            .Setup(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry))
            .Returns(true);
        MissionMemberEntered? entered = null;
        messageBroker.Subscribe<MissionMemberEntered>(payload => entered = payload.What);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("current", InstanceId, 0));
        DrainGameThread();

        Assert.True(entered.HasValue);
        Assert.Equal("current", entered.Value.ControllerId);
        Assert.Equal(InstanceId, entered.Value.InstanceId);
        Assert.False(entered.Value.IsFirstMember);
    }

    [Fact]
    public void MissionEntered_DuplicateDoesNotPublishCompletionResetEvent()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51014), 14);
        var existingPeer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51015), 15);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        var ownCredential = Guid.NewGuid();
        var existingCredential = Guid.NewGuid();
        var entry = new MissionEntryResult(
            "current",
            InstanceId,
            MissionEntryStatus.Unchanged,
            ownCredential,
            new[] { ("existing", existingPeer, existingCredential) },
            Array.Empty<MissionDeparture>(),
            isFirstMember: false);
        missionManager
            .Setup(manager => manager.TryEnterMission(peer, "current", InstanceId, out entry))
            .Returns(true);
        MissionMemberEntered? entered = null;
        messageBroker.Subscribe<MissionMemberEntered>(payload => entered = payload.What);
        var network = new TestNetwork();
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, network, playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("current", InstanceId, 0));
        DrainGameThread();

        Assert.False(entered.HasValue);
        Assert.Equal(
            ownCredential,
            Assert.Single(network.GetPeerMessagesFromType<NetworkMissionCredentialIssued>(peer))
                .PeerCredential);
        var existingAnnouncement = Assert.Single(
            network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(peer));
        Assert.Equal("existing", existingAnnouncement.ControllerId);
        Assert.Equal(existingCredential, existingAnnouncement.PeerCredential);
        var entrantAnnouncement = Assert.Single(
            network.GetPeerMessagesFromType<NetworkMissionPeerEntered>(existingPeer));
        Assert.Equal("current", entrantAnnouncement.ControllerId);
        Assert.Equal(ownCredential, entrantAnnouncement.PeerCredential);
    }

    [Fact]
    public void MissionEntered_RejectsPeerReplacedByReconnect()
    {
        var oldPeer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51009), 9);
        var currentPeer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51010), 10);
        var playerManager = CreatePlayerManager(currentPeer, "current");
        string staleControllerId = null;
        playerManager.Setup(manager => manager.TryGetCurrentController(oldPeer, out staleControllerId)).Returns(false);
        var missionManager = new Mock<IMissionManager>();
        var messageBroker = new TestMessageBroker();
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(oldPeer, new NetworkMissionEntered("current", InstanceId, 0));

        missionManager.Verify(
            manager => manager.TryEnterMission(
                It.IsAny<NetPeer>(), It.IsAny<string>(), It.IsAny<string>(), out It.Ref<MissionEntryResult>.IsAny),
            Times.Never);
    }

    [Fact]
    public void MissionLeft_PublishesNothingWhenMembershipWasNotRemoved()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51011), 11);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(peer, "current");
        MissionDeparture published = null!;
        MissionMemberDeparted? departed = null;
        messageBroker.Subscribe<MissionMemberDeparted>(payload => departed = payload.What);
        missionManager
            .Setup(manager => manager.TryLeaveMission(peer, "current", InstanceId, out published))
            .Returns(false);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionLeft("stale", InstanceId));
        DrainGameThread();

        Assert.False(departed.HasValue);
    }

    [Fact]
    public void MissionLeft_RemovesEntryThatWasStillQueued()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51012), 12);
        var messageBroker = new TestMessageBroker();
        var playerManager = CreatePlayerManager(peer, "current");
        var missionManager = new MissionManager(playerManager.Object);
        MissionMemberDeparted? departed = null;
        messageBroker.Subscribe<MissionMemberDeparted>(payload => departed = payload.What);
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager, new TestNetwork(), playerManager.Object, LandPolicy);

        messageBroker.Publish(peer, new NetworkMissionEntered("current", InstanceId, 0));
        messageBroker.Publish(peer, new NetworkMissionLeft("current", InstanceId));
        DrainGameThread();

        Assert.False(missionManager.TryGetControllers(InstanceId, out _));
        Assert.False(missionManager.TryGetRelayTarget(peer, InstanceId, "current", out _, out _));
        // A leave withdraws the party, on land as at sea.
        Assert.True(departed.HasValue);
        Assert.True(departed.Value.WasRetreat);
        Assert.True(departed.Value.Withdraws);
    }

    // D4: a naval disconnect reaches the remaining members as a leave, so they withdraw the party as on a leave; a land one
    // stays a disconnect for the host to adopt. The server's own handlers see the withdrawal, but no retreat, so no final
    // health came.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayerDisconnected_ReachesTheMembersAsALeaveOnlyAtSea(bool naval)
    {
        var dropped = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51016), 16);
        var remaining = CreatePeer(new IPEndPoint(IPAddress.Loopback, 51017), 17);
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        missionManager.Setup(manager => manager.HandleDisconnect(dropped)).Returns(new[]
        {
            new MissionDeparture("dropped", InstanceId, new[] { ("remaining", remaining) }),
        });
        var policy = Mock.Of<IBattleHostRetentionPolicy>(rules => rules.DisconnectWithdraws(InstanceId) == naval);
        MissionMemberDeparted? departed = null;
        messageBroker.Subscribe<MissionMemberDeparted>(payload => departed = payload.What);
        var network = new TestNetwork();
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, network, CreatePlayerManager(dropped, "dropped").Object, policy);

        messageBroker.Publish(this, new PlayerDisconnected(dropped, default));
        DrainGameThread();

        Assert.Equal(naval ? 1 : 0, network.GetPeerMessagesFromType<MissionPeerLeft>(remaining).Count());
        Assert.Equal(naval ? 0 : 1, network.GetPeerMessagesFromType<MissionPeerDisconnected>(remaining).Count());
        Assert.True(departed.HasValue);
        Assert.False(departed.Value.WasRetreat);
        Assert.Equal(naval, departed.Value.Withdraws);
    }

    [Fact]
    public void IntroductionRequestAuthorizesOnlyTheRequestingCampaignPeer()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 53001), 1);
        var unknownPeer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 53002), 2);
        var playerManager = CreatePlayerManager(peer, "current");
        var missionManager = new MissionManager(playerManager.Object);
        var broker = new TestMessageBroker();
        var network = new TestNetwork();
        using var handler = new ServerMissionMembershipHandler(broker, missionManager, network, playerManager.Object, LandPolicy);
        var request = new NetworkRequestMissionIntroduction(InstanceId, Guid.NewGuid());

        broker.Publish(unknownPeer, request);
        DrainGameThread();
        Assert.Empty(network.SentNetworkMessages);
        broker.Publish(peer, request);
        DrainGameThread();

        var reply = Assert.Single(network.GetPeerMessagesFromType<NetworkMissionIntroductionAuthorized>(peer));
        Assert.Equal(request.InstanceId, reply.InstanceId);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.True(Guid.TryParseExact(reply.Token, "N", out var token));
        Assert.NotEqual(Guid.Empty, token);
    }

    [Fact]
    public void IntroductionRequestAfterDisconnectCleanupCannotReauthorizeRetiredPeer()
    {
        var peer = CreatePeer(new IPEndPoint(IPAddress.Loopback, 53001), 1);
        var playerManager = CreatePlayerManager(peer, "current");
        var missionManager = new MissionManager(playerManager.Object);
        var broker = new TestMessageBroker();
        var network = new TestNetwork();
        using var handler = new ServerMissionMembershipHandler(broker, missionManager, network, playerManager.Object, LandPolicy);
        missionManager.HandleDisconnect(peer);

        broker.Publish(peer, new NetworkRequestMissionIntroduction(InstanceId, Guid.NewGuid()));
        DrainGameThread();

        Assert.Empty(network.SentNetworkMessages);
    }

    private static TestNetwork PublishEntry(
        NetPeer newcomer,
        string newcomerControllerId,
        NetPeer existing,
        string existingControllerId,
        ISessionTunnelIdentityResolver tunnelHost)
    {
        var messageBroker = new TestMessageBroker();
        var missionManager = new Mock<IMissionManager>();
        var playerManager = CreatePlayerManager(newcomer, newcomerControllerId);
        IReadOnlyList<(string controllerId, NetPeer peer, Guid peerCredential)> existingMembers =
            new List<(string controllerId, NetPeer peer, Guid peerCredential)>
        {
            (existingControllerId, existing, Guid.NewGuid()),
        };
        var entry = new MissionEntryResult(
            newcomerControllerId,
            InstanceId,
            MissionEntryStatus.Entered,
            Guid.NewGuid(),
            existingMembers,
            Array.Empty<MissionDeparture>(),
            isFirstMember: false);
        missionManager
            .Setup(manager => manager.TryEnterMission(
                newcomer,
                newcomerControllerId,
                InstanceId,
                out entry))
            .Returns(true);

        var network = new TestNetwork();
        using var handler = new ServerMissionMembershipHandler(
            messageBroker, missionManager.Object, network, playerManager.Object, LandPolicy, tunnelHost);

        messageBroker.Publish(newcomer, new NetworkMissionEntered(newcomerControllerId, InstanceId, 0));
        DrainGameThread();
        return network;
    }

    private static Mock<IPlayerManager> CreatePlayerManager(NetPeer peer, string controllerId)
    {
        var playerManager = new Mock<IPlayerManager>();
        var mappedControllerId = controllerId;
        var mappedPeer = peer;
        playerManager.Setup(manager => manager.TryGetCurrentController(peer, out mappedControllerId)).Returns(true);
        playerManager.Setup(manager => manager.TryGetPeer(controllerId, out mappedPeer)).Returns(true);
        return playerManager;
    }

    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

    private static NetPeer CreatePeer(IPEndPoint endpoint, int id)
        => (NetPeer)PeerConstructor.Invoke(new object[] { new NetManager(null), endpoint, id });

    private static void MapSteamId(
        Mock<ISessionTunnelIdentityResolver> tunnelHost,
        IPEndPoint endpoint,
        ulong steamId)
    {
        var mappedSteamId = steamId;
        tunnelHost
            .Setup(host => host.TryGetRemoteSteamId(
                It.Is<IPEndPoint>(actual => actual.Equals(endpoint)),
                out mappedSteamId))
            .Returns(true);
    }

    private static void RunWithManagedServer(int ownerProcessId, Action test)
    {
        var previousOwnerProcessId = ManagedServerConfig.OwnerProcessId;
        try
        {
            ManagedServerConfig.OwnerProcessId = ownerProcessId;
            test();
        }
        finally
        {
            ManagedServerConfig.OwnerProcessId = previousOwnerProcessId;
        }
    }
}
