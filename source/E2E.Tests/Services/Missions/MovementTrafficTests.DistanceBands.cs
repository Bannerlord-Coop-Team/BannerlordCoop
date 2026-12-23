using System;
using System.Linq;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using Missions.Messages;
using Missions.Services.Network;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

public partial class MovementTrafficTests
{
    [Fact]
    public void PollMovement_FarAgentChangeIsHeldUntilItsBandIntervalThenSentPerRecipient()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("placed", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("unplaced", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            IAgentMovementHandler handler = component.AgentMovementHandler;

            Agent focus = SpawnRider(mock);
            Guid focusId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("placed", focusId, 2, focus));
            Agent farAgent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(farAgent, out var mirror));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, farAgent));
            float farX = MovementDistanceBands.FarDistance + 100f;
            mirror.Position = new Vec3(farX, 0f, 0f);

            handler.Configure(MovementCadenceProfile.Battle);
            broker.Publish(this, new NetworkMovementReceiverCap("placed", 40, 1, 1024 * 1024, focusId));

            handler.PollMovement(0f);
            network.DirectPacketSends.Clear();

            // Four 40 Hz ticks with a change on each: only the last reaches the 10 Hz Far interval.
            for (int i = 1; i <= 4; i++)
            {
                mirror.Position = new Vec3(farX + i, 0f, 0f);
                handler.PollMovement(0.025f);
            }

            Assert.Equal(4, MovementPacketsTo(network, "unplaced").Length);
            MovementPacket placed = Assert.Single(MovementPacketsTo(network, "placed"));
            Assert.Equal(farX + 4f, Assert.Single(placed.Agents).Position.X);

            // A single held change, with no later change to carry it, still goes out once the interval passes.
            network.DirectPacketSends.Clear();
            mirror.Position = new Vec3(farX + 5f, 0f, 0f);
            for (int i = 1; i <= 4; i++)
                handler.PollMovement(0.025f);

            MovementPacket delivered = Assert.Single(MovementPacketsTo(network, "placed"));
            Assert.Equal(farX + 5f, Assert.Single(delivered.Agents).Position.X);
        });
    }

    [Fact]
    public void PollMovement_FarMountedRiderKeepsTheMountRate()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("placed", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            IAgentMovementHandler handler = component.AgentMovementHandler;

            Agent focus = SpawnRider(mock);
            Guid focusId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("placed", focusId, 2, focus));
            Agent farRider = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(farRider, out var mirror));
            float farX = MovementDistanceBands.FarDistance + 100f;
            mirror.Position = new Vec3(farX, 0f, 0f);
            mock.SpawnMount(farRider);
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, farRider));

            handler.Configure(MovementCadenceProfile.Battle);
            broker.Publish(this, new NetworkMovementReceiverCap("placed", 40, 1, 1024 * 1024, focusId));

            handler.PollMovement(0f);
            network.DirectPacketSends.Clear();

            // The ridden horse moves in its rider's pose, so the rider gets the 20 Hz mount floor, not 10 Hz.
            for (int i = 1; i <= 4; i++)
            {
                mirror.Position = new Vec3(farX + i, 0f, 0f);
                handler.PollMovement(0.025f);
            }

            AgentData[] sent = MovementPacketsTo(network, "placed").SelectMany(packet => packet.Agents).ToArray();
            Assert.Equal(new[] { farX + 2f, farX + 4f }, sent.Select(data => data.Position.X));
            Assert.All(sent, data => Assert.NotNull(data.MountData));
        });
    }

    [Fact]
    public void PollMovement_FarRiderDismountIsSentWithoutWaitingForItsBand()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("placed", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            IAgentMovementHandler handler = component.AgentMovementHandler;

            Agent focus = SpawnRider(mock);
            Guid focusId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("placed", focusId, 2, focus));
            Agent farRider = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(farRider, out var mirror));
            mirror.Position = new Vec3(MovementDistanceBands.FarDistance + 100f, 0f, 0f);
            mock.SpawnMount(farRider);
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, farRider));

            handler.Configure(MovementCadenceProfile.Battle);
            broker.Publish(this, new NetworkMovementReceiverCap("placed", 40, 1, 1024 * 1024, focusId));

            handler.PollMovement(0f);
            network.DirectPacketSends.Clear();

            // One 40 Hz tick is well inside the Far interval, but a dismount never waits.
            mirror.MountAgent = null;
            handler.PollMovement(0.025f);

            AgentData sent = Assert.Single(MovementPacketsTo(network, "placed").SelectMany(packet => packet.Agents));
            Assert.Null(sent.MountData);
        });
    }

    private static MovementPacket[] MovementPacketsTo(MockBattleNetwork network, string controllerId) =>
        network.DirectPacketSends
            .Where(send => send.ControllerId == controllerId)
            .Select(send => send.Packet)
            .OfType<MovementPacket>()
            .ToArray();
}
