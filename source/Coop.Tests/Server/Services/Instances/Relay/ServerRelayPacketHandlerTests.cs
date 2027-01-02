using Common.Network;
using Common.PacketHandlers;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Relay;
using Coop.Tests.Mocks;
using GameInterface.Services.Players;
using LiteNetLib;
using Moq;
using Xunit;

namespace Coop.Tests.Server.Services.Instances.Relay;

public class ServerRelayPacketHandlerTests
{
    private const string InstanceId = "MapEvent_Created_0000";

    [Fact]
    public void RelayedPayloadReachesItsTargetNamingItsSource()
    {
        var network = new TestNetwork();
        NetPeer source = network.CreatePeer();
        NetPeer target = network.CreatePeer("127.0.0.2");
        var missionManager = new MissionManager(Mock.Of<IPlayerManager>());
        Assert.True(missionManager.TryEnterMission(source, "source", InstanceId, out var entry));
        Assert.True(missionManager.TryEnterMission(target, "target", InstanceId, out _));
        var handler = new ServerRelayPacketHandler(
            Mock.Of<IPacketManager>(), missionManager, Mock.Of<IRelayDropLog>(), network);
        byte[] payload = { 1, 2, 3 };

        handler.HandlePacket(source, new RelayPacket(DeliveryMethod.ReliableOrdered, InstanceId, "target", payload));

        var (peer, sent) = Assert.Single(network.ImmediateSends);
        Assert.Same(target, peer);
        var forwarded = Assert.IsType<RelayPacket>(sent);
        Assert.Equal("source", forwarded.ControllerId);
        Assert.Equal(entry.PeerCredential, forwarded.SourceCredential);
        Assert.Equal(InstanceId, forwarded.InstanceId);
        Assert.Equal(DeliveryMethod.ReliableOrdered, forwarded.DeliveryMethod);
        Assert.Same(payload, forwarded.Payload);
    }
}
