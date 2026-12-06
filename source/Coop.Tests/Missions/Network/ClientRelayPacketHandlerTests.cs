using Common.BattleBenchmark;
using Common.Messaging;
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
    private static readonly DateTime Now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private readonly MessageBroker broker = new MessageBroker();
    private readonly List<string> applied = new List<string>();
    private readonly NetPeer server = new TestNetwork().CreatePeer();
    private readonly ClientRelayPacketHandler handler;

    public ClientRelayPacketHandlerTests()
    {
        var controllerIdProvider = new Mock<IControllerIdProvider>();
        controllerIdProvider.SetupGet(provider => provider.ControllerId).Returns("local");
        var missionContext = new MissionContext(broker, controllerIdProvider.Object);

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
            Mock.Of<IBattleBenchmarkRecorder>());
    }

    [Fact]
    public void RelayThatBeatsItsSendersEntryAppliesAfterEveryEntrySubscriber()
    {
        // Subscribed after the handler, like the per-mission spawners that clear a returning sender's withdrawal.
        Action<MessagePayload<NetworkMissionPeerEntered>> missionSubscriber = _ => applied.Add("entered");
        broker.Subscribe(missionSubscriber);

        handler.HandlePacket(server, Relay("sender", 1), Now);
        Assert.Empty(applied);

        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));

        Assert.Equal(new[] { "entered", "payload 1" }, applied);
        GC.KeepAlive(missionSubscriber);
    }

    [Fact]
    public void RelayFromADepartedSenderIsNeverAppliedOnceItsHoldExpires()
    {
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));
        broker.Publish(this, new NetworkMissionPeerEntered("other", InstanceId));
        broker.Publish(this, new MissionPeerLeft("sender", InstanceId));

        handler.HandlePacket(server, Relay("sender", 1), Now);
        handler.HandlePacket(server, Relay("other", 2), Now + ClientRelayPacketHandler.HoldTimeout);
        broker.Publish(this, new NetworkMissionPeerEntered("sender", InstanceId));

        Assert.Equal(new[] { "payload 2" }, applied);
    }

    private static RelayPacket Relay(string sender, byte marker) =>
        new RelayPacket(DeliveryMethod.ReliableOrdered, InstanceId, sender, new[] { marker });
}
