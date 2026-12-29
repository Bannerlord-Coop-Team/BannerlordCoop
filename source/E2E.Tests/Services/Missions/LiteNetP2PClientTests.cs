using Coop.Api.Messaging;
using Common;
using Common.BattleBenchmark;
using Common.Messaging;
using Common.Logging;
using Common.Util;
using System.Net.Sockets;
using Common.Network;
using Common.Network.Data;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using E2E.Tests.Environment.Extensions;
using GameInterface.Services.Entity;
using GameInterface.Surrogates;
using HarmonyLib;
using LiteNetLib;
using Missions.Agents.Handlers;
using Missions.Battles;
using Missions.Data;
using Missions.Messages;
using Missions.Agents.Packets;
using Missions.Services.Network;
using Moq;
using System.Collections.Concurrent;
using System.Reflection;
using System.Net;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Services.Missions;

public class LiteNetP2PClientTests
{
    private static NatPunchModule? capturedNatModule;
    private static readonly List<string> CapturedPunchTokens = new();

    [Fact]
    public void IntroductionAuthorizationIgnoresStaleReplyAfterSameInstanceReentry()
    {
        var config = new Mock<INetworkConfig>();
        var relayNetwork = new Mock<IRelayNetwork>();
        relayNetwork.SetupGet(network => network.ServerEndpoint)
            .Returns(new IPEndPoint(IPAddress.Loopback, 53001));
        var requests = new List<NetworkRequestMissionIntroduction>();
        relayNetwork.Setup(network => network.SendAll(It.IsAny<IMessage>()))
            .Callback<IMessage>(message => requests.Add(Assert.IsType<NetworkRequestMissionIntroduction>(message)));
        var broker = new TestMessageBroker();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        using var client = new LiteNetP2PClient(
            config.Object,
            relayNetwork.Object,
            Mock.Of<IMissionContext>(),
            serializer,
            broker,
            Mock.Of<IPacketManager>(),
            Mock.Of<IMessagePacketHandler>(),
            Mock.Of<IControllerIdProvider>(),
            Mock.Of<ISteamMissionBridge>(),
            new MovementPacketCompressor(serializer, new MovementSnapshotCodec()),
            Mock.Of<IReliableMessageBatcher<string>>(),
            () => new ReceivePathDiagnostics());
        var requestField = typeof(LiteNetP2PClient).GetField(
            "introductionRequestId", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var netManager = (NetManager)typeof(LiteNetP2PClient)
            .GetField("netManager", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(client)!;
        var sendRequest = AccessTools.Method(typeof(NatPunchModule), nameof(NatPunchModule.SendNatIntroduceRequest),
            new[] { typeof(IPEndPoint), typeof(string) });
        var harmony = new Harmony($"coop.tests.mission-authorization.{Guid.NewGuid():N}");
        harmony.Patch(sendRequest, prefix: new HarmonyMethod(typeof(LiteNetP2PClientTests), nameof(CapturePunch)));
        capturedNatModule = netManager.NatPunchModule;
        CapturedPunchTokens.Clear();
        try
        {
            client.ConnectToInstance("town_ES1|tavern");
            Assert.Empty(requests);
            broker.Publish(this, new NetworkMissionCredentialIssued("town_ES1|tavern", Guid.NewGuid()));
            var firstRequest = Assert.Single(requests);
            client.DisconnectPeers();
            broker.Publish(this, new NetworkMissionIntroductionAuthorized(
                firstRequest.InstanceId, firstRequest.RequestId, "unused"));
            Assert.Equal(Guid.Empty, requestField.GetValue(client));

            client.ConnectToInstance(firstRequest.InstanceId);
            Assert.Single(requests);
            broker.Publish(this, new NetworkMissionCredentialIssued(firstRequest.InstanceId, Guid.NewGuid()));
            Assert.Equal(2, requests.Count);
            var currentRequest = requests[1];
            Assert.NotEqual(firstRequest.RequestId, currentRequest.RequestId);
            broker.Publish(this, new NetworkMissionIntroductionAuthorized(
                firstRequest.InstanceId, firstRequest.RequestId, "unused"));
            Assert.Equal(currentRequest.RequestId, requestField.GetValue(client));
            Assert.Empty(CapturedPunchTokens);

            string token = Guid.NewGuid().ToString("N");
            var reply = new NetworkMissionIntroductionAuthorized(currentRequest.InstanceId, currentRequest.RequestId, token);
            broker.Publish(this, reply);
            Assert.Equal(Guid.Empty, requestField.GetValue(client));
            broker.Publish(this, reply);
            Assert.Equal(Guid.Empty, requestField.GetValue(client));
            Assert.Equal(token, Assert.Single(CapturedPunchTokens));
        }
        finally
        {
            capturedNatModule = null;
            CapturedPunchTokens.Clear();
            harmony.Unpatch(sendRequest, HarmonyPatchType.Prefix, harmony.Id);
        }
    }

    private static bool CapturePunch(NatPunchModule __instance, string additionalInfo)
    {
        if (!ReferenceEquals(__instance, capturedNatModule)) return true;
        CapturedPunchTokens.Add(additionalInfo);
        return false;
    }

    [Fact]
    public async Task PeerPromotion_ConcurrentReliableSend_DoesNotInvertLocks()
    {
        const string controllerId = "promoting-peer";
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var config = new Mock<INetworkConfig>();
        var relayNetwork = new Mock<IRelayNetwork>();
        var missionContext = new Mock<IMissionContext>();
        var routeOrder = new ConcurrentQueue<string>();
        relayNetwork
            .Setup(network => network.SendAll(It.IsAny<IPacket>()))
            .Callback<IPacket>(packet => routeOrder.Enqueue(
                serializer.Deserialize(((RelayPacket)packet).Payload) is NetworkMissionDirectStreamStarted ? "barrier" : "relay"));
        missionContext
            .Setup(context => context.MapPeer(controllerId, It.IsAny<NetPeer>()))
            .Callback<string, NetPeer>((_, _) => routeOrder.Enqueue("map"));
        var messageBroker = new Mock<IMessageBroker>();
        var packetManager = new Mock<IPacketManager>();
        var messagePacketHandler = new Mock<IMessagePacketHandler>();
        var controllerIdProvider = new Mock<IControllerIdProvider>();
        var steamBridge = new Mock<ISteamMissionBridge>();
        using var batcher = new PromotionRaceBatcher();
        using var client = new LiteNetP2PClient(
            config.Object,
            relayNetwork.Object,
            missionContext.Object,
            serializer,
            messageBroker.Object,
            packetManager.Object,
            messagePacketHandler.Object,
            controllerIdProvider.Object,
            steamBridge.Object,
            new MovementPacketCompressor(serializer, new MovementSnapshotCodec()),
            batcher, () => new Common.Logging.ReceivePathDiagnostics());
        NetPeer peer = NetPeerExtensions.CreatePeer(97);
        GetPendingPeerControllers(client)[peer] = controllerId;
        Guid peerCredential = Guid.NewGuid();
        GetControllerPeerCredentials(client)[controllerId] = peerCredential;
        GetPeerCredentials(client)[peer] = peerCredential;

        Task reliableSend = Task.Run(() => client.Send(
            controllerId,
            new NetworkBattleAgentDied(
                Guid.NewGuid(),
                wounded: false,
                Guid.Empty,
                inflictedDamage: 1,
                BoneBodyPartType.Head,
                hasKillFeedContext: true)));
        Assert.True(batcher.SendEntered.Wait(TimeSpan.FromSeconds(5)));

        Task promotion = Task.Run(() => client.OnPeerConnected(peer));

        Task concurrentWork = Task.WhenAll(reliableSend, promotion);
        Task completed = await Task.WhenAny(
            concurrentWork,
            Task.Delay(TimeSpan.FromSeconds(15)));

        Assert.Same(concurrentWork, completed);
        await concurrentWork;
        Assert.True(batcher.PromotionFlushAcquiredBuffer);
        Assert.Equal(new[] { "relay", "map", "barrier" }, routeOrder);
        missionContext.Verify(context => context.MapPeer(controllerId, peer), Times.Once);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PeerPromotion_PublishesAndAppliesRelayedSpawnBeforeDirectDeployment(bool relayFirst, bool awaitingMembership)
    {
        using var link = new PromotionFixture(awaitingMembership);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        if (relayFirst) link.DeliverRelay();
        link.DeliverDirect();
        if (awaitingMembership) link.AnnounceSender();
        link.Receiver.Update(TimeSpan.Zero);
        if (!relayFirst) link.DeliverRelay();

        link.AssertOrder("spawn", "deployment");
    }

    [Fact]
    public void Fallback_WithNoDirectPayloadsKeepsRelayedUpdatesInOrder()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.DeliverRelay();

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();

        link.AssertOrder("spawn", "deployment");
    }

    [Fact]
    public void FallbackMarker_AfterDirectSpawnQueuedDoesNotRejectTheStream()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.SendSecondSpawn();
        link.DeliverDirect();

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();

        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        link.AssertOrder("spawn", "second spawn", "deployment");
    }

    [Fact]
    public void DirectSpawnAfterRelayMarker_IsCountedBeforeFallbackDeployment()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.DeliverRelay();
        link.DeliverDirect();
        link.SendSecondSpawn();
        link.DeliverDirect();

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.RelayDelivery = Task.Run(link.DeliverRelay);

        Assert.True(link.RelayDelivery.Wait(TimeSpan.FromSeconds(5)));
        link.AssertAppliedOrder("spawn", "second spawn", "deployment");
    }

    [Fact]
    public void PromotionBeforeRelayStartsAndCountsDirectStream()
    {
        using var link = new PromotionFixture();
        link.ConnectDirect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();

        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();

        link.AssertOrder("deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Fact]
    public void RelayRelease_WhileTheDirectPollerUpdates_KeepsHeldUpdatesInOrder()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.SendSecondSpawn();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.BeforeSpawnRecord = () =>
        {
            Task directPoller = Task.Run(() => link.Receiver.Update(TimeSpan.Zero));
            Assert.True(directPoller.Wait(TimeSpan.FromSeconds(5)));
        };

        link.DeliverRelay();

        link.AssertOrder("spawn", "second spawn", "deployment");
    }

    [Fact]
    public void DirectStreamEnd_WakesWhenTheDirectPeerDrops()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.DeliverRelay();
        link.DeliverDirect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));

        Task relay = Task.Run(link.DeliverRelay);

        Assert.False(relay.Wait(TimeSpan.FromMilliseconds(250)));
        link.DisconnectReceiver();
        Assert.True(relay.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        Assert.False(link.ReceiverContext.TryGetPeer("sender", out _));
    }

    [Fact]
    public void DirectStreamEnd_WhenPayloadsNeverArrive_RejectsTheStream()
    {
        using var link = new PromotionFixture();
        link.Receiver.StreamEndTimeout = TimeSpan.FromMilliseconds(50);
        link.Promote();
        link.DeliverRelay();
        link.DeliverDirect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));

        Task relay = Task.Run(link.DeliverRelay);

        Assert.True(relay.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        link.AssertAppliedOrder("spawn");
    }

    [Fact]
    public void DirectStreamEnd_WaitsForAConcurrentDirectUpdateBeforeRelayingTheNextUpdate()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.DeliverRelay();
        link.DeliverDirect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.BeforeDeploymentRecord = () =>
        {
            link.RelayDelivery = Task.Run(link.DeliverRelay);
            Assert.False(link.RelayDelivery.Wait(TimeSpan.FromMilliseconds(250)));
        };

        link.DeliverDirect();

        Assert.True(link.RelayDelivery.Wait(TimeSpan.FromSeconds(5)));
        link.AssertOrder("spawn", "deployment", "activation");
    }

    [Fact]
    public void SteamRouteDropDuringDirectDrain_AppliesTheRemainingUpdatesInOrder()
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverReliableUnordered();
        link.DeliverRelay();
        link.AnnounceSender();
        link.DeliverDirect();
        link.BeforeDeploymentRecord = link.DropSteamRoute;

        link.Receiver.Update(TimeSpan.Zero);
        link.DisconnectReceiver();

        link.AssertOrder("spawn", "deployment", "activation");
    }

    [Fact]
    public void SteamRouteDropDuringDirectDecode_RejectsTheStream()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();
        link.AfterDeserialize = decoded =>
        {
            if (decoded is NetworkBattleDeploymentFinished) link.DropSteamRoute();
        };

        link.DeliverDirect();
        link.DisconnectReceiver();
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();

        Assert.True(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        link.AssertAppliedOrder("spawn");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReconnectedPeerStartsANewDirectStreamAfterFallback(bool directRouteFirst)
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.DeliverRelay();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.FallBack();

        link.Reconnect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        if (directRouteFirst)
        {
            link.DeliverDirectReconnect();
            link.DeliverRelay();
        }
        else
        {
            link.DeliverRelay();
            link.DeliverDirectReconnect();
        }

        link.AssertOrder("spawn", "deployment", "deployment");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fallback_DeploymentWaitsForBothReceivedSpawnBatches(bool awaitingMembership)
    {
        using var link = new PromotionFixture(awaitingMembership);
        link.Promote();
        link.SendSecondSpawn();
        link.DeliverDirect();
        link.Receiver.Update(TimeSpan.Zero);

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();
        if (awaitingMembership) link.AnnounceSender();

        link.AssertOrder("spawn", "second spawn", "deployment");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fallback_WhenRelayMarkerArrivesFirst_RejectsAnIncompleteDirectStream(bool awaitingMembership)
    {
        using var link = new PromotionFixture(awaitingMembership);
        link.Promote();
        link.SendSecondSpawn();
        link.DeliverRelay();

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();
        if (awaitingMembership) link.AnnounceSender();
        link.DeliverDirect();

        link.AssertOrder("spawn");
    }

    [Fact]
    public void SocketDisconnectBeforeMarker_PreservesAcceptedDeploymentUntilRelayCatchesUp()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.Receiver.Update(TimeSpan.Zero);

        link.DisconnectReceiver();
        link.DeliverRelay();

        link.AssertOrder("spawn", "deployment");
    }

    [Theory]
    [InlineData(false, "disconnect")]
    [InlineData(false, "steam")]
    [InlineData(true, "disconnect")]
    [InlineData(true, "during-confirmation")]
    public void SocketLostAroundMembership_ReleasesDeploymentBeforeFallback(bool previousEntry, string drop)
    {
        using var link = new PromotionFixture(awaitingMembership: true, previousEntry: previousEntry);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();
        link.DeliverDirect();
        if (drop == "during-confirmation")
        {
            link.AfterDeserialize = message =>
            {
                if (message is not NetworkMissionDirectStreamStarted) return;
                link.AfterDeserialize = null!;
                link.DropSteamRoute();
                link.DisconnectReceiver();
            };
        }
        else
        {
            if (drop == "steam") link.DropSteamRoute();
            link.DisconnectReceiver();
        }
        link.AnnounceSender(steamId: 12345);
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();

        link.AssertOrder("spawn", "deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        Assert.False(link.ReceiverContext.TryGetPeer("sender", out _));
    }

    [Fact]
    public void PreviousEntry_DoesNotReleaseTheDirectMarkerBeforeTheCurrentEntry()
    {
        using var link = new PromotionFixture(awaitingMembership: true, previousEntry: true);
        link.Promote();
        link.DeliverDirect();
        link.DeliverRelay();

        link.SendSecondSpawn();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.DisconnectReceiver();
        link.AssertOrder();

        link.AnnounceSender();
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();

        link.AssertOrder("spawn", "second spawn", "deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Fact]
    public void PreviousEntryBetweenSpawnAndMarker_KeepsBothHeldUntilTheCurrentEntry()
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverFirstRelay();
        link.ReceiverBroker.Publish(this, new NetworkMissionPeerEntered("sender", "previous", 0, Guid.NewGuid()));
        link.DeliverRelay();
        link.DeliverDirect();
        link.DisconnectReceiver();
        link.AssertOrder();

        link.AnnounceSender();

        link.AssertOrder("spawn", "deployment");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Fact]
    public void SocketLostWithOnlyTheDirectMarker_DoesNotTimeOutWaitingForRelay()
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.DeliverFirstRelay();
        link.DeliverReliableUnordered();
        link.DeliverDirect();
        link.DisconnectReceiver();
        link.AnnounceSender();
        link.AdvanceDirectWait(LiteNetP2PClient.RelayMarkerTimeout + TimeSpan.FromSeconds(1));
        link.Receiver.Update(TimeSpan.Zero);

        link.FallBack();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();

        link.AssertOrder("spawn", "deployment");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Fact]
    public void ReconnectBeforeMembership_DrainsBothSocketsInRelayOrder()
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.DisconnectReceiver();
        link.FallBack();
        link.Reconnect(sameEndpoint: true);
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverDirectReconnect();
        link.DeliverRelay();
        link.AnnounceSender();

        link.AssertOrder("spawn", "deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        Assert.True(link.ReceiverContext.TryGetPeer("sender", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FallbackBeforeMembership_WaitsForTheReturningSendersCredential(bool steamReplacement)
    {
        using var link = new PromotionFixture(awaitingMembership: true, replacingSender: steamReplacement,
            previousEntry: !steamReplacement);
        link.Promote();
        link.DeliverRelay();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.DisconnectReceiver();
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();

        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        link.AssertOrder();
        link.AnnounceSender(steamId: 12345);

        link.AssertOrder("spawn", "deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("leave")]
    [InlineData("disconnect")]
    [InlineData("replacement")]
    [InlineData("late-first-entry")]
    public void SteamReplacement_WaitsForItsOwnEntryAcrossEarlierMembershipChanges(string earlierChange)
    {
        using var link = new PromotionFixture(awaitingMembership: true, replacingSender: earlierChange != "late-first-entry");
        link.Promote();
        link.DeliverDirect();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverRelay();
        // Only the marker has reached the replacement socket when the old membership ends.
        if (earlierChange == "leave")
            link.ReceiverBroker.Publish(this, new MissionPeerLeft("sender", PromotionFixture.Instance));
        if (earlierChange == "disconnect")
            link.ReceiverBroker.Publish(this, new MissionPeerDisconnected("sender", PromotionFixture.Instance));
        link.AssertSteamRouteOpen();
        link.DeliverDirect();
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();
        link.DisconnectReceiver();
        if (earlierChange is "replacement" or "late-first-entry")
            link.ReceiverBroker.Publish(this, new NetworkMissionPeerEntered("sender", PromotionFixture.Instance, 12345, Guid.NewGuid()));
        link.AssertOrder();
        link.AnnounceSender(steamId: 12345);

        link.AssertOrder("spawn", "deployment", "activation");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Fact]
    public void MissionDeparture_InvalidatesDeploymentHeldAfterSocketDisconnect()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.DeliverFirstRelay();
        link.DisconnectReceiver();
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.ReceiverBroker.Publish(this, new MissionPeerLeft("sender", PromotionFixture.Instance));
        link.ReceiverBroker.Publish(this, new NetworkMissionPeerEntered("sender", PromotionFixture.Instance, 0, Guid.NewGuid()));
        link.DeliverRelay();

        link.AssertOrder("spawn");
        Assert.False(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(60)]
    public void ExpiredSpawn_RejectsDirectDeploymentEvenWhenTheRelayMarkerSurvives(int markerDelaySeconds)
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverFirstRelay();
        link.DeliverDirect();
        var delay = TimeSpan.FromSeconds(markerDelaySeconds);
        link.AdvanceRelayClock(delay);
        link.DeliverRelay();
        link.AdvanceRelayClock(HeldRelayPayloads.HoldTimeout - delay);

        link.AnnounceSender();

        Assert.True(link.ReceiverContext.IsUpdateStreamIncomplete("sender"));
        link.AssertOrder();
    }

    [Fact]
    public void MissingRelayMarker_FailsTheDirectRouteAtTheDeadline()
    {
        using var link = new PromotionFixture(awaitingMembership: true);
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.DeliverDirect();
        link.AnnounceSender();
        link.Receiver.Update(TimeSpan.Zero);
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverDirect();
        Assert.True(link.ReceiverContext.TryGetPeer("sender", out _));
        link.AdvanceDirectWait(LiteNetP2PClient.RelayMarkerTimeout);
        link.Receiver.Update(TimeSpan.Zero);

        Assert.False(link.ReceiverContext.TryGetPeer("sender", out _));
        link.FallBack();
        link.Send(new NetworkBattleActivated(PromotionFixture.Instance));
        link.DeliverRelay();
        link.AssertOrder();
    }

    [Fact]
    public void RelayDeadline_DoesNotCountTimeBeforeTheDirectWaitOpened()
    {
        using var link = new PromotionFixture();
        link.Promote();
        link.Send(new NetworkBattleDeploymentFinished("sender"));
        link.AdvanceDirectWait(LiteNetP2PClient.RelayMarkerTimeout);
        link.DeliverDirect();
        link.Receiver.Update(TimeSpan.Zero);
        link.DeliverRelay();

        link.AssertOrder("spawn", "deployment");
    }

    /// <summary>Captures the two ordered routes separately so each test controls when the receiver sees them.</summary>
    private sealed class PromotionFixture : IDisposable
    {
        public const string Instance = "MapEvent_Created_0000";
        public readonly MessageBroker ReceiverBroker = new();
        public readonly MissionContext ReceiverContext;
        public readonly LiteNetP2PClient Receiver;
        private DateTime now = DateTime.UtcNow;

        private readonly MessageBroker senderBroker = new();
        private readonly MissionContext senderContext;
        private readonly LiteNetP2PClient sender;
        private readonly MessagePacketHandler messages;
        private readonly ClientRelayPacketHandler relayHandler;
        private readonly NetPeer server = NetPeerExtensions.CreatePeer(90);
        private readonly NetPeer outgoing = NetPeerExtensions.CreatePeer(91);
        private readonly NetPeer incoming = NetPeerExtensions.CreatePeer(92);
        private readonly NetPeer outgoingReconnect = NetPeerExtensions.CreatePeer(93);
        private readonly NetPeer incomingReconnect = NetPeerExtensions.CreatePeer(94);
        private readonly Mock<ISteamMissionBridge> receiverSteamBridge = new();
        private readonly Guid senderCredential = Guid.NewGuid();
        private readonly Guid receiverCredential = Guid.NewGuid();
        private readonly List<byte[]> direct = new();
        private readonly List<byte[]> directReconnect = new();
        private readonly Queue<RelayPacket> forwarded = new();
        private readonly List<string> published = new();
        private readonly List<string> applied = new();
        private readonly BattleAgentSpawnBatchCodec codec = new();
        private readonly BattleAgentSpawnData first = CreateSpawn(1);
        private readonly BattleAgentSpawnData second = CreateSpawn(2);
        private readonly ProtoBufSerializer serializer = new(new SerializableTypeMapper());
        private readonly Harmony harmony = new($"coop.tests.mission-promotion.{Guid.NewGuid():N}");
        private readonly MethodInfo send = AccessTools.Method(typeof(NetPeer), nameof(NetPeer.Send),
            new[] { typeof(byte[]), typeof(DeliveryMethod) });
        private readonly int previousThread;
        private readonly IDisposable queue;
        private long timestamp;

        public PromotionFixture(bool awaitingMembership = false, bool replacingSender = false, bool previousEntry = false)
        {
            _ = new SurrogateCollection();
            var relay = new Mock<IRelayNetwork>();
            relay.Setup(network => network.SendAll(It.IsAny<IPacket>())).Callback<IPacket>(packet =>
            {
                var sent = Assert.IsType<RelayPacket>(packet);
                Assert.Equal("receiver", sent.ControllerId);
                var packetToForward = sent.ForwardedBy("sender", senderCredential);
                forwarded.Enqueue(serializer.Deserialize<RelayPacket>(serializer.Serialize(packetToForward)));
            });
            var senderId = Mock.Of<IControllerIdProvider>(provider => provider.ControllerId == "sender");
            var receiverId = Mock.Of<IControllerIdProvider>(provider => provider.ControllerId == "receiver");
            senderContext = new MissionContext(senderBroker, senderId);
            ReceiverContext = new MissionContext(ReceiverBroker, receiverId);
            var packets = new PacketManager();
            messages = new MessagePacketHandler(ReceiverBroker, packets, serializer);
            relayHandler = new ClientRelayPacketHandler(packets, messages, ReceiverBroker, ReceiverContext,
                serializer, Mock.Of<IBattleBenchmarkRecorder>(), () => now, Mock.Of<Serilog.ILogger>());
            sender = CreateClient(senderBroker, senderContext, senderId, serializer, relay.Object);
            var receiverSerializer = new Mock<ICommonSerializer>();
            receiverSerializer.Setup(value => value.Serialize(It.IsAny<object>()))
                .Returns<object>(serializer.Serialize);
            receiverSerializer.Setup(value => value.Deserialize(It.IsAny<byte[]>()))
                .Returns<byte[]>(data =>
                {
                    object decoded = serializer.Deserialize(data);
                    AfterDeserialize?.Invoke(decoded);
                    return decoded;
                });
            Receiver = CreateClient(
                ReceiverBroker,
                ReceiverContext,
                receiverId,
                receiverSerializer.Object,
                Mock.Of<IRelayNetwork>(),
                receiverSteamBridge.Object);
            Receiver.GetTimestamp = () => timestamp;
            outgoing.Tag = direct;
            sender.ConnectToInstance(Instance);
            Receiver.ConnectToInstance(Instance);
            // An entry still in flight from the previous instance must not confirm this socket.
            if (previousEntry)
                ReceiverBroker.Publish(server, new NetworkMissionPeerEntered("sender", "previous", 0, Guid.NewGuid()));
            senderBroker.Publish(server, new NetworkMissionCredentialIssued(Instance, senderCredential));
            ReceiverBroker.Publish(server, new NetworkMissionCredentialIssued(Instance, receiverCredential));
            senderBroker.Publish(server, new NetworkMissionPeerEntered("receiver", Instance, 0, receiverCredential));
            relayHandler.HandlePacket(server, RelayPacket.EntryBarrier(Instance, ReceiverContext.Generation));
            if (replacingSender)
                ReceiverBroker.Publish(server, new NetworkMissionPeerEntered("sender", Instance, 12345, Guid.NewGuid()));
            else if (!awaitingMembership) AnnounceSender();
            GetPendingPeerControllers(Receiver)[incoming] = "sender";
            GetPeerCredentials(Receiver)[incoming] = senderCredential;
            GetPeerSteamIds(Receiver)[incoming] = 12345;
            Receiver.OnPeerConnected(incoming);

            ReceiverBroker.Subscribe<NetworkSpawnBattleAgents>(OnSpawn);
            ReceiverBroker.Subscribe<NetworkBattleDeploymentFinished>(OnDeployment);
            ReceiverBroker.Subscribe<NetworkBattleActivated>(_ => Record("activation"));
            harmony.Patch(send, prefix: new HarmonyMethod(typeof(LiteNetP2PClientTests), nameof(CaptureDirectSend)));
            previousThread = GameThread.Instance.GameThreadId;
            queue = GameThread.ActivateQueue(new GameThread.QueueContext());

            LiteNetP2PClient CreateClient(
                MessageBroker broker,
                MissionContext context,
                IControllerIdProvider id,
                ICommonSerializer clientSerializer,
                IRelayNetwork network,
                ISteamMissionBridge steam = null) =>
                new(Mock.Of<INetworkConfig>(config => config.IsTunneled), network, context, clientSerializer, broker,
                    packets, messages, id, steam ?? Mock.Of<ISteamMissionBridge>(), Mock.Of<IMovementPacketCompressor>(),
                    new ReliableMessageBatcher<string>(clientSerializer), () => new ReceivePathDiagnostics());
        }

        public void ConnectDirect()
        {
            GetPendingPeerControllers(sender)[outgoing] = "receiver";
            GetPeerCredentials(sender)[outgoing] = receiverCredential;
            sender.OnPeerConnected(outgoing);
        }

        public void Promote()
        {
            Send(codec.Encode(new[] { first }, SpawnBatchPurpose.Deployment).Single());
            Assert.Single(forwarded);
            GetPendingPeerControllers(sender)[outgoing] = "receiver";
            GetPeerCredentials(sender)[outgoing] = receiverCredential;
            sender.OnPeerConnected(outgoing);
            var marker = serializer.Deserialize<NetworkMissionDirectStreamStarted>(Assert.Single(direct));
            Assert.NotEqual(Guid.Empty, marker.Id);
            Assert.Equal("sender", marker.ControllerId);
            Assert.Equal(marker.Id, serializer.Deserialize<NetworkMissionDirectStreamStarted>(forwarded.Last().Payload).Id);
        }

        public void AnnounceSender(ulong steamId = 0) =>
            ReceiverBroker.Publish(server, new NetworkMissionPeerEntered("sender", Instance, steamId, senderCredential));

        public void SendSecondSpawn() => Send(codec.Encode(new[] { second }, SpawnBatchPurpose.Deployment).Single());

        public void Send(IMessage message)
        {
            bool mapped = senderContext.TryGetPeer("receiver", out _);
            int before = mapped ? DirectCount() : CountRelayedMessages();
            sender.Send("receiver", message);
            sender.FlushPendingMessages();
            Assert.Equal(before + 1, mapped ? DirectCount() : CountRelayedMessages());

            int DirectCount() => direct.Count + directReconnect.Count;

            int CountRelayedMessages() =>
                forwarded.Count(packet => serializer.Deserialize(packet.Payload) is not NetworkMissionDirectStreamStarted &&
                    serializer.Deserialize(packet.Payload) is not NetworkMissionDirectStreamEnded);
        }

        public void AdvanceRelayClock(TimeSpan time) => now += time;

        public void AdvanceDirectWait(TimeSpan time) => timestamp += (long)(time.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);

        public void FallBack() => sender.OnPeerDisconnected(outgoing, default);

        public void Reconnect(bool sameEndpoint = false)
        {
            outgoingReconnect.Tag = directReconnect;
            GetPendingPeerControllers(sender)[outgoingReconnect] = "receiver";
            GetPeerCredentials(sender)[outgoingReconnect] = receiverCredential;
            sender.OnPeerConnected(outgoingReconnect);

            if (sameEndpoint) incomingReconnect.Port = incoming.Port;
            GetPendingPeerControllers(Receiver)[incomingReconnect] = "sender";
            GetPeerCredentials(Receiver)[incomingReconnect] = senderCredential;
            Receiver.OnPeerConnected(incomingReconnect);
        }

        public void DisconnectReceiver() => Receiver.OnPeerDisconnected(incoming, default);

        public void AssertSteamRouteOpen() => receiverSteamBridge.Verify(bridge => bridge.Disconnect(12345), Times.Never);

        public void DropSteamRoute()
        {
            receiverSteamBridge.Raise(bridge => bridge.PeerDisconnected += null, 12345UL);
        }

        public void DeliverRelay()
        {
            Assert.NotEmpty(forwarded);
            while (forwarded.Count > 0) DeliverFirstRelay();
        }

        public void DeliverFirstRelay() => relayHandler.HandlePacket(server, forwarded.Dequeue());

        public void DeliverDirect()
        {
            Deliver(direct, incoming);
        }

        public void DeliverDirectReconnect()
        {
            Deliver(directReconnect, incomingReconnect);
        }

        public void DeliverReliableUnordered()
        {
            byte[] data = serializer.Serialize(new AgentActionPacket(
                "sender", Array.Empty<Guid>(), Array.Empty<AgentActionData>(), Array.Empty<long>()));
            var reader = ObjectHelper.SkipConstructor<NetPacketReader>();
            reader.SetSource(data);
            Receiver.OnNetworkReceive(incoming, reader, 0, DeliveryMethod.ReliableUnordered);
        }

        public Action<object> AfterDeserialize { get; set; }
        public Action BeforeSpawnRecord { get; set; }
        public Action BeforeDeploymentRecord { get; set; }
        public Task RelayDelivery { get; set; }

        private void Deliver(List<byte[]> payloads, NetPeer peer)
        {
            Assert.NotEmpty(payloads);
            foreach (byte[] data in payloads)
            {
                var reader = ObjectHelper.SkipConstructor<NetPacketReader>();
                reader.SetSource(data);
                Receiver.OnNetworkReceive(peer, reader, 0, DeliveryMethod.ReliableOrdered);
            }
            payloads.Clear();
        }

        public void AssertOrder(params string[] expected)
        {
            AssertAppliedOrder(expected);
            Assert.Equal(expected, published);
        }

        public void AssertAppliedOrder(params string[] expected)
        {
            int previousThread = GameThread.Instance.GameThreadId;
            GameThread.Instance.MarkGameThread();
            try
            {
                Receiver.Update(TimeSpan.Zero);
                GameThread.Instance.Update(TimeSpan.Zero);
                GameThread.Instance.Update(TimeSpan.Zero);
                Assert.Equal(expected, applied);
            }
            finally
            {
                GameThread.Instance.RestoreGameThread(previousThread);
            }
        }

        private static BattleAgentSpawnData CreateSpawn(ushort movementId) =>
            new(Guid.NewGuid(), "imperial_infantry", new Vec3(movementId, 2, 0), BattleSideEnum.Attacker,
                100f, "sender", "map_event_party", movementId, default(Equipment), default(BodyProperties),
                missionEquipmentData: null, movementId: movementId, movementScopeId: "sender:scope", authorityRevision: 4);

        private void OnSpawn(MessagePayload<NetworkSpawnBattleAgents> payload)
        {
            if (!codec.TryDecode(payload.What, out var agents)) return;
            Guid id = agents.Single().AgentId;
            if (id == first.AgentId)
            {
                Record("spawn");
                return;
            }

            if (id == second.AgentId)
            {
                BeforeSpawnRecord?.Invoke();
                Record("second spawn");
                return;
            }

            Record("unknown spawn");
        }

        private void OnDeployment(MessagePayload<NetworkBattleDeploymentFinished> payload)
        {
            BeforeDeploymentRecord?.Invoke();
            Record("deployment");
        }

        private void Record(string update)
        {
            published.Add(update);
            GameThread.RunSafe(() => applied.Add(update));
        }

        public void Dispose()
        {
            harmony.Unpatch(send, HarmonyPatchType.Prefix, harmony.Id);
            GameThread.Instance.RestoreGameThread(previousThread);
            queue.Dispose();
            sender.Dispose();
            RelayDelivery?.Wait(TimeSpan.FromSeconds(5));
            Receiver.Dispose();
            relayHandler.Dispose();
            messages.Dispose();
            senderContext.Dispose();
            ReceiverContext.Dispose();
            senderBroker.Dispose();
            ReceiverBroker.Dispose();
        }
    }

    private static bool CaptureDirectSend(NetPeer __instance, byte[] __0, DeliveryMethod __1)
    {
        if (__instance.Tag is not List<byte[]> direct) return true;
        Assert.Equal(DeliveryMethod.ReliableOrdered, __1);
        direct.Add(__0);
        return false;
    }

    [Theory]
    [InlineData(false, DeliveryMethod.ReliableOrdered)]
    [InlineData(true, DeliveryMethod.ReliableOrdered)]
    [InlineData(false, DeliveryMethod.Unreliable)]
    [InlineData(true, DeliveryMethod.Unreliable)]
    public void OnNetworkReceive_CountsMappingDecisionWithoutChangingDispatch(bool mapped, DeliveryMethod deliveryMethod)
    {
        var serializer = new Mock<ICommonSerializer>();
        var packet = new Mock<IPacket>();
        byte[] bytes = { 1, 2, 3 };
        serializer.Setup(s => s.Deserialize(It.IsAny<byte[]>())).Returns(packet.Object);
        var packetManager = new Mock<IPacketManager>();
        var context = new Mock<IMissionContext>();
        var diagnostics = new Mock<IReceivePathDiagnostics>();
        using var client = new LiteNetP2PClient(
            Mock.Of<INetworkConfig>(), Mock.Of<IRelayNetwork>(), context.Object,
            serializer.Object, Mock.Of<IMessageBroker>(), packetManager.Object,
            Mock.Of<IMessagePacketHandler>(), Mock.Of<IControllerIdProvider>(),
            Mock.Of<ISteamMissionBridge>(), Mock.Of<IMovementPacketCompressor>(),
            new ReliableMessageBatcher<string>(serializer.Object), () => diagnostics.Object);
        client.ConnectToInstance("diagnostic-instance");
        NetPeer peer = NetPeerExtensions.CreatePeer(98);
        GetPendingPeerControllers(client)[peer] = "receiving-peer";
        if (mapped)
        {
            Guid credential = Guid.NewGuid();
            GetControllerPeerCredentials(client)["receiving-peer"] = credential;
            GetPeerCredentials(client)[peer] = credential;
            client.OnPeerConnected(peer);
        }
        var reader = ObjectHelper.SkipConstructor<NetPacketReader>();
        reader.SetSource(bytes);

        client.OnNetworkReceive(peer, reader, 0, deliveryMethod);

        bool buffered = !mapped && deliveryMethod == DeliveryMethod.ReliableOrdered;
        ReceivePathEvent expectedEvent = mapped ? ReceivePathEvent.MappedReceive :
            buffered ? ReceivePathEvent.PendingReliableBuffered : ReceivePathEvent.UnmappedDrop;
        diagnostics.Verify(d => d.Record(
            expectedEvent, 3, SocketError.Success), Times.Once);
        serializer.Verify(s => s.Deserialize(It.IsAny<byte[]>()), mapped ? Times.Once() : Times.Never());
        packetManager.Verify(p => p.HandleReceive(peer, packet.Object), mapped ? Times.Once() : Times.Never());
        Assert.Equal(mapped || buffered ? 0 : 3, reader.AvailableBytes);
    }

    private static Dictionary<NetPeer, string> GetPendingPeerControllers(LiteNetP2PClient client)
    {
        FieldInfo field = typeof(LiteNetP2PClient).GetField(
            "pendingPeerControllers",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<Dictionary<NetPeer, string>>(field.GetValue(client));
    }

    private static Dictionary<string, Guid> GetControllerPeerCredentials(LiteNetP2PClient client)
    {
        FieldInfo field = typeof(LiteNetP2PClient).GetField(
            "controllerPeerCredentials",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<Dictionary<string, Guid>>(field.GetValue(client));
    }

    private static Dictionary<NetPeer, Guid> GetPeerCredentials(LiteNetP2PClient client)
    {
        FieldInfo field = typeof(LiteNetP2PClient).GetField(
            "peerCredentials",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<Dictionary<NetPeer, Guid>>(field.GetValue(client));
    }

    private static Dictionary<NetPeer, ulong> GetPeerSteamIds(LiteNetP2PClient client)
    {
        FieldInfo field = typeof(LiteNetP2PClient).GetField(
            "peerSteamIds",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<Dictionary<NetPeer, ulong>>(field.GetValue(client));
    }

    private sealed class PromotionRaceBatcher : IReliableMessageBatcher<string>, IDisposable
    {
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
        private readonly object destinationBuffer = new object();
        private readonly ManualResetEventSlim promotionFlushEntered = new ManualResetEventSlim(false);

        public ManualResetEventSlim SendEntered { get; } = new ManualResetEventSlim(false);
        public bool PromotionFlushAcquiredBuffer { get; private set; }

        public event Action<AggregateMessagePacket, int> AggregateSent
        {
            add { }
            remove { }
        }

        public void Send(
            string destination,
            byte[] messagePayload,
            int maxPacketBytes,
            Action<string, byte[]> sendReliableOrdered)
        {
            lock (destinationBuffer)
            {
                SendEntered.Set();
                if (!promotionFlushEntered.Wait(LockTimeout))
                    throw new TimeoutException("Peer promotion did not start its reliable flush");

                sendReliableOrdered(destination, messagePayload);
            }
        }

        public void SendImmediate(
            string destination,
            byte[] messagePayload,
            Action<string, byte[]> sendReliableOrdered)
        {
            Send(destination, messagePayload, int.MaxValue, sendReliableOrdered);
        }

        public void Flush(
            string destination,
            Action<string, byte[]> sendReliableOrdered)
        {
            EnterPromotionFlush(null);
        }

        public void FlushThen(
            string destination,
            Action<string, byte[]> sendReliableOrdered,
            Action sendAfterFlush)
        {
            EnterPromotionFlush(sendAfterFlush);
        }

        private void EnterPromotionFlush(Action? sendAfterFlush)
        {
            promotionFlushEntered.Set();
            bool lockTaken = false;
            try
            {
                Monitor.TryEnter(destinationBuffer, LockTimeout, ref lockTaken);
                PromotionFlushAcquiredBuffer = lockTaken;
                if (lockTaken) sendAfterFlush?.Invoke();
            }
            finally
            {
                if (lockTaken) Monitor.Exit(destinationBuffer);
            }
        }

        public void FlushAll(
            Func<string, bool> isConnected,
            Action<string, byte[]> sendReliableOrdered)
        {
        }

        public void Remove(string destination)
        {
        }

        public void Clear()
        {
        }

        public void Dispose()
        {
            promotionFlushEntered.Dispose();
            SendEntered.Dispose();
        }
    }
}
