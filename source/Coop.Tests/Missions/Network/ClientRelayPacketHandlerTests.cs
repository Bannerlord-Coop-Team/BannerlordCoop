using Common.BattleBenchmark;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Coop.Tests.Mocks;
using GameInterface.Services.Entity;
using LiteNetLib;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Missions.Network;

public class ClientRelayPacketHandlerTests
{
    private const string InstanceId = "MapEvent_Created_0000";

    private readonly MessageBroker broker = new MessageBroker();
    private readonly List<string> applied = new List<string>();
    private readonly NetPeer server = new TestNetwork().CreatePeer();
    private readonly MissionContext missionContext;
    private readonly ClientRelayPacketHandler handler;
    private DateTime utcNow = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    public ClientRelayPacketHandlerTests()
    {
        var controllerIdProvider = new Mock<IControllerIdProvider>();
        controllerIdProvider.SetupGet(provider => provider.ControllerId).Returns("local");
        missionContext = new MissionContext(broker, controllerIdProvider.Object);

        var packet = Mock.Of<IPacket>();
        var serializer = new Mock<ICommonSerializer>();
        serializer.Setup(value => value.Deserialize(It.IsAny<byte[]>()))
            .Returns<byte[]>(payload =>
            {
                applied.Add("payload " + payload[0]);
                return packet;
            });

        handler = new ClientRelayPacketHandler(
            Mock.Of<IPacketManager>(),
            Mock.Of<IMessagePacketHandler>(),
            broker,
            missionContext,
            serializer.Object,
            Mock.Of<IBattleBenchmarkRecorder>(),
            () => utcNow,
            Mock.Of<Serilog.ILogger>());
    }

    [Fact]
    public void RelayThatBeatsItsSendersEntryAppliesAfterEveryEntrySubscriber()
    {
        // Subscribed after the handler, like the per-mission spawners that clear a returning sender's withdrawal.
        Action<MessagePayload<NetworkMissionPeerEntered>> missionSubscriber = _ => applied.Add("entered");
        broker.Subscribe(missionSubscriber);

        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        handler.HandlePacket(server, Relay("sender", 1));
        Assert.Empty(applied);

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));

        Assert.Equal(new[] { "entered", "payload 1" }, applied);
        // The broker holds subscribers weakly.
        GC.KeepAlive(missionSubscriber);
    }

    [Fact]
    public void RelayHeldPastItsTimeoutIsNotAppliedWhenItsSenderEnters()
    {
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        handler.HandlePacket(server, Relay("sender", 1));
        utcNow += HeldRelayPayloads.HoldTimeout;

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        handler.HandlePacket(server, Relay("sender", 2));

        Assert.Equal(new[] { "payload 2" }, applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReconnectBeforeTheFirstEntryKeepsTheReplacementSpawnAndMarkerTogether(bool spawnExpires)
    {
        var original = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        handler.HandlePacket(server, Relay("sender", 1, replacement));
        if (spawnExpires) utcNow += HeldRelayPayloads.HoldTimeout;

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, original));
        handler.HandlePacket(server, Relay("sender", 2, replacement));
        Assert.False(missionContext.HasIncompleteUpdateStreams);
        Assert.Empty(applied);

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, replacement));

        Assert.Equal(spawnExpires, missionContext.HasIncompleteUpdateStreams);
        if (spawnExpires)
            Assert.Empty(applied);
        else
            Assert.Equal(new[] { "payload 1", "payload 2" }, applied);
    }

    [Fact]
    public void ExpiredRelayFromBeforeTheSenderLeftDoesNotFailItsNextVisit()
    {
        var previous = Guid.NewGuid();
        var current = Guid.NewGuid();
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, previous));
        broker.Publish(this, new MissionPeerLeft("sender", InstanceId));
        handler.HandlePacket(server, Relay("sender", 1, previous));
        utcNow += TimeSpan.FromSeconds(2);
        handler.HandlePacket(server, Relay("sender", 2, previous));
        handler.HandlePacket(server, Relay("sender", 3, current));
        utcNow += HeldRelayPayloads.HoldTimeout - TimeSpan.FromSeconds(2);

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, current));
        handler.HandlePacket(server, Relay("sender", 4, current));

        Assert.False(missionContext.HasIncompleteUpdateStreams);
        Assert.Equal(new[] { "payload 3", "payload 4" }, applied);
    }

    [Fact]
    public void LateEntryWhileAwayDoesNotConfirmTheSenderOnReentry()
    {
        var entry = new NetworkMissionPeerEntered("sender", InstanceId, 0, Guid.NewGuid());
        missionContext.EndInstance();
        broker.Publish(this, entry);

        missionContext.BeginInstance(InstanceId);
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, missionContext.Generation));
        handler.HandlePacket(server, Relay("sender", 1, entry.PeerCredential));
        Assert.Empty(applied);

        broker.Publish(this, entry);
        Assert.Equal(new[] { "payload 1" }, applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyRelaysForPendingVisitsCountTowardTheHoldLimit(bool superseded)
    {
        var previous = Guid.NewGuid();
        var current = Guid.NewGuid();
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, missionContext.Generation));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, previous));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, Guid.NewGuid()));

        var delayed = Relay("sender", 1, superseded ? previous : current);
        for (int i = 0; i < LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer; i++)
            handler.HandlePacket(server, delayed);
        handler.HandlePacket(server, Relay("sender", 2, current));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, current));

        Assert.Equal(!superseded, missionContext.HasIncompleteUpdateStreams);
        if (superseded)
            Assert.Equal(new[] { "payload 2" }, applied);
        else
            Assert.Empty(applied);
    }

    [Fact]
    public void RelayForwardedBeforeThisClientsReentryIsNotApplied()
    {
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        missionContext.EndInstance();
        handler.HandlePacket(server, Relay("sender", 1));

        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 1));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        handler.HandlePacket(server, Relay("sender", 2));

        Assert.Equal(new[] { "payload 2" }, applied);
    }

    [Fact]
    public void LateBarrierFromAnEarlierVisitDoesNotAdmitThatVisitsRelays()
    {
        // The client entered at generation 0 and left before that entry's barrier made it through the relay backlog.
        missionContext.EndInstance();
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        handler.HandlePacket(server, Relay("sender", 1));

        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 1));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        handler.HandlePacket(server, Relay("sender", 2));

        Assert.Equal(new[] { "payload 2" }, applied);
    }

    [Fact]
    public void RelayHeldBeforeThisClientsLeaveIsNotAppliedWhenItsSenderEntersTheNextVisit()
    {
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        handler.HandlePacket(server, Relay("sender", 1));
        missionContext.EndInstance();

        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 1));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        handler.HandlePacket(server, Relay("sender", 2));

        Assert.Equal(new[] { "payload 2" }, applied);
    }

    [Fact]
    public void ReturningSendersHeldRelaySurvivesThePreviousDeparture()
    {
        var previous = Guid.NewGuid();
        var current = Guid.NewGuid();
        handler.HandlePacket(server, RelayPacket.EntryBarrier(InstanceId, generation: 0));
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, previous));
        handler.HandlePacket(server, Relay("sender", 1, current));

        broker.Publish(this, new MissionPeerLeft("sender", InstanceId));
        Assert.Empty(applied);
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId, 0, current));

        Assert.Equal(new[] { "payload 1" }, applied);
    }

    private static RelayPacket Relay(string sender, byte marker, Guid credential = default) =>
        new RelayPacket(DeliveryMethod.ReliableOrdered, InstanceId, "local", new[] { marker }).ForwardedBy(sender, credential);
}
