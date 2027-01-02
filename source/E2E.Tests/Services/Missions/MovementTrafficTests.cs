using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Common.BattleBenchmark;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations;
using LiteNetLib;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

/// <summary>Regression coverage for movement traffic and delivery selection.</summary>
public partial class MovementTrafficTests : MissionTestEnvironment
{
    private readonly ITestOutputHelper output;

    public MovementTrafficTests(ITestOutputHelper output) : base(output)
    {
        this.output = output;
    }

    [Fact]
    public void PollMovement_StampsRidersAndStandaloneMountsWithIncreasingCaptureSequence()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var handler = peer.Resolve<ICoopMissionComponent>().AgentMovementHandler;
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount();
            Agent riddenHorse = mock.SpawnMount(rider);
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 1, rider, 3));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 3, riddenHorse, 7));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 2, horse));
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));

            handler.PollMovement(0f);
            var firstPacket = Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());
            long first = firstPacket.SampleSequence;
            Assert.Equal(7, Assert.Single(firstPacket.Agents).MountData.MountAuthorityRevision);
            Assert.Equal(3, Assert.Single(firstPacket.AuthorityRevisions));
            Assert.True(first > 0);
            Assert.Equal(first, Assert.Single(network.NetworkSentPackets.GetPackets<MountMovementPacket>()).SampleSequence);
            network.NetworkSentPackets.Packets.Clear();
            riderMirror.Position = new Vec3(1f, 0f, 0f);
            horseMirror.Position = new Vec3(1f, 0f, 0f);
            handler.PollMovement(0.026f);
            long second = Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>()).SampleSequence;
            Assert.True(second > first);
            Assert.Equal(second, Assert.Single(network.NetworkSentPackets.GetPackets<MountMovementPacket>()).SampleSequence);
        });
    }

    [Fact]
    public void PollMovement_UsesFortyHertzCadenceAndSkipsUnchangedAgents()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var mirrors = new List<MirrorAgent>();

            for (int i = 0; i < 4; i++)
            {
                Agent agent = SpawnRider(mock);
                Assert.True(AgentMirror.TryGet(agent, out var mirror));
                mirrors.Add(mirror);
                Assert.True(registry.TryRegisterAgent(
                    "peer", Guid.NewGuid(), (ushort)(i + 1), agent));
            }

            component.AgentMovementHandler.PollMovement(0f);
            Assert.Equal(new[] { 4 }, network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .Select(packet => packet.AgentIds.Length));

            network.NetworkSentPackets.Packets.Clear();
            foreach (MirrorAgent mirror in mirrors)
                mirror.Position = new Vec3(1f, 0f, 0f);

            component.AgentMovementHandler.PollMovement(0.024f);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());

            component.AgentMovementHandler.PollMovement(0.002f);
            Assert.Equal(new[] { 4 }, network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .Select(packet => packet.AgentIds.Length));

            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());
        });
    }

    [Fact]
    public void PollMovement_NonHumanNonMountSendsMovementWithoutEquipment()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent animal = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(animal, out var mirror));
            mirror.IsHuman = false;
            mirror.IsMount = false;
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), animal));

            component.AgentMovementHandler.PollMovement(0f);

            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());
        });
    }

    [Fact]
    public void PollMovement_TournamentProfileUsesSixtyHertzCadence()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 1, agent));
            component.AgentMovementHandler.Configure(MovementCadenceProfile.Tournament);

            component.AgentMovementHandler.PollMovement(0f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());

            network.NetworkSentPackets.Packets.Clear();
            mirror.Position = new Vec3(1f, 0f, 0f);
            component.AgentMovementHandler.PollMovement(0.016f);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());

            component.AgentMovementHandler.PollMovement(0.001f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());
        });
    }

    [Fact]
    public void PollMovement_FrameRateRecoveryRetriesAfterRepeatedConfirmationFailures()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            _ = CreateMovementMission(fixture, peer);
            var component = peer.Resolve<ICoopMissionComponent>();
            component.AgentMovementHandler.Dispose();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var rateController = new FixedBulkSendCostMovementRateController(
                new MovementRateController(
                    network,
                    peer.Resolve<IMessageBroker>(),
                    peer.Resolve<IControllerIdProvider>(),
                    peer.Resolve<IMissionContext>(),
                    frameLimitProvider: () => 60),
                bulkSendMillisecondsPerPoll: 1d);
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                peer.Resolve<IMessageBroker>(),
                peer.Resolve<INetworkAgentRegistry>(),
                peer.Resolve<IControllerIdProvider>(),
                peer.Resolve<IMovementBatchSender>(),
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                rateController,
                peer.Resolve<IMovementPriorityScheduler>(),
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());
            handler.Configure(MovementCadenceProfile.Battle);

            PollMovementWindow(handler, framesPerSecond: 20);
            Assert.Equal(10, handler.MovementRate.BulkHz);

            foreach (int expectedRate in new[] { 15, 20, 30, 40 })
            {
                PollMovementEvaluations(
                    handler,
                    network,
                    framesPerSecond: 60,
                    evaluations: 4);

                Assert.Equal(expectedRate, handler.MovementRate.BulkHz);
            }

            for (int i = 0; i < 3; i++)
            {
                PollMovementEvaluations(
                    handler,
                    network,
                    framesPerSecond: 60,
                    evaluations: 4);
                Assert.Equal(60, handler.MovementRate.BulkHz);

                PollMovementEvaluations(
                    handler,
                    network,
                    framesPerSecond: 57,
                    evaluations: 1);
                Assert.InRange(handler.MovementRate.FramesPerSecond, 56.5f, 57.5f);
                Assert.Equal(57, handler.MovementRate.BulkPollsPerSecond);
                Assert.Equal(40, handler.MovementRate.PerformanceCeilingHz);
                Assert.Equal(40, handler.MovementRate.BulkHz);
            }

            PollMovementEvaluations(
                handler,
                network,
                framesPerSecond: 60,
                evaluations: 4);

            Assert.Equal(60, handler.MovementRate.BulkHz);
        });
    }

    [Fact]
    public void PollMovement_SamplesPopulationImmediatelyAndThenOncePerSecond()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            component.AgentMovementHandler.Dispose();
            var populationReports = new List<(int ActiveAgents, int LocallyControlledAgents)>();
            var rateController = new Mock<IMovementRateController>();
            rateController
                .Setup(controller => controller.AdvanceFrame(It.IsAny<float>()))
                .Returns(new MovementCadence(60, 60));
            rateController
                .Setup(controller => controller.GetReceiverCapHz(It.IsAny<string>()))
                .Returns(60);
            rateController
                .Setup(controller => controller.ReportPopulation(It.IsAny<int>(), It.IsAny<int>()))
                .Callback<int, int>((activeAgents, locallyControlledAgents) =>
                    populationReports.Add((activeAgents, locallyControlledAgents)));
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                peer.Resolve<IMessageBroker>(),
                registry,
                peer.Resolve<IControllerIdProvider>(),
                new MovementBatchSender(
                    network,
                    new MovementPacketCompressor(serializer, new MovementSnapshotCodec()),
                    CreateTestTrafficBudget),
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                rateController.Object,
                peer.Resolve<IMovementPriorityScheduler>(),
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());

            Agent locallyControlledAgent = SpawnRider(mock);
            Agent remoteControlledAgent = SpawnRider(mock);
            SpawnRider(mock);
            Guid locallyControlledAgentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent(
                "peer",
                locallyControlledAgentId,
                1,
                locallyControlledAgent));
            Assert.True(registry.TryRegisterAgent(
                "remote-peer",
                Guid.NewGuid(),
                2,
                remoteControlledAgent));

            handler.PollMovement(0f);

            Assert.Equal(new[] { (ActiveAgents: 3, LocallyControlledAgents: 1) },
                populationReports);

            for (int i = 0; i < 59; i++)
                handler.PollMovement(1f / 60f);

            Assert.Single(populationReports);
            Assert.True(registry.TryTransferAuthority(
                "remote-peer",
                locallyControlledAgentId));

            handler.PollMovement(0.02f);

            Assert.Equal(2, populationReports.Count);
            Assert.Equal((3, 0), populationReports[1]);
        });
    }

    [Fact]
    public void PollMovement_BattlePriorityCadenceIncludesPlayerAndCurrentMount()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent rider = SpawnRider(mock);
            Agent mount = mock.SpawnMount(rider);
            Agent formationAgent = SpawnRider(mock);
            mock.MainAgent = rider;
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            Assert.True(AgentMirror.TryGet(formationAgent, out var formationMirror));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 1, rider));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 2, mount));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 3, formationAgent));
            component.AgentMovementHandler.Configure(MovementCadenceProfile.Battle);
            Assert.True(component.AgentMovementHandler.TrySetForcedBulkHz(10, out _));

            component.AgentMovementHandler.PollMovement(0f);
            network.NetworkSentPackets.Packets.Clear();
            mountMirror.Position = new Vec3(2f, 0f, 0f);
            formationMirror.Position = new Vec3(3f, 0f, 0f);

            component.AgentMovementHandler.PollMovement(0.024f);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());
            Assert.Empty(network.NetworkSentPackets.GetPackets<MountMovementPacket>());

            component.AgentMovementHandler.PollMovement(0.002f);

            MovementPacket movement = Assert.Single(
                network.NetworkSentPackets.GetPackets<MovementPacket>());
            Assert.Equal(new ushort[] { 1 }, movement.AgentIds);
            AgentMountData mountData = Assert.Single(movement.Agents).MountData;
            Assert.NotNull(mountData);
            Assert.Equal(2f, mountData.MountPosition.X);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MountMovementPacket>());
        });
    }

    [Fact]
    public void PollMovement_PriorityPollsDoNotAdvanceBulkRecipientRotation()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("first", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("second", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("third", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("fourth", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            component.AgentMovementHandler.Dispose();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var rateController = new Mock<IMovementRateController>();
            rateController
                .Setup(value => value.AdvanceFrame(It.IsAny<float>()))
                .Returns(new MovementCadence(10, 40));
            rateController
                .Setup(value => value.GetReceiverCapHz(It.IsAny<string>()))
                .Returns(10);
            rateController
                .Setup(value => value.GetReceiverIncomingBytesPerSecond(It.IsAny<string>()))
                .Returns(1024 * 1024);
            var budgets = new Queue<IMovementTrafficBudget>(new[]
            {
                new MovementTrafficBudget(100, 10),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
            });
            var priorityScheduler = new MovementPriorityScheduler();
            var sender = new MovementBatchSender(
                network,
                new FixedSizeMovementPacketCompressor(10),
                new QueueMovementTrafficBudgetFactory(budgets),
                priorityScheduler,
                new MovementNetworkSettings(
                    100d / MovementNetworkSettings.BytesPerMiB,
                    1d));
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                broker,
                registry,
                peer.Resolve<IControllerIdProvider>(),
                sender,
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                rateController.Object,
                priorityScheduler,
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());
            Assert.True(registry.TryRegisterAgent(
                "owner", Guid.NewGuid(), 1, SpawnRider(mock)));

            handler.PollMovement(0f);
            SerializedPacketSend firstSend = Assert.Single(network.SerializedPacketSends);
            network.SerializedPacketSends.Clear();
            network.DirectPacketSends.Clear();

            for (int i = 0; i < 4; i++)
                handler.PollMovement(0.025f);
            SerializedPacketSend secondSend = Assert.Single(network.SerializedPacketSends);

            Assert.NotEqual(firstSend.ControllerId, secondSend.ControllerId);
            string[] recipients = { "first", "second", "third", "fourth" };
            Assert.Contains(firstSend.ControllerId, recipients);
            Assert.Contains(secondSend.ControllerId, recipients);
        });
    }

    [Fact]
    public void PollMovement_RecipientRotationAdvancesFromRouteThatActuallySends()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("first", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("second", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("third", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("fourth", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            component.AgentMovementHandler.Dispose();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var rateController = new Mock<IMovementRateController>();
            rateController
                .Setup(value => value.AdvanceFrame(It.IsAny<float>()))
                .Returns(new MovementCadence(40, 40));
            rateController
                .Setup(value => value.GetReceiverCapHz(It.IsAny<string>()))
                .Returns(40);
            rateController
                .Setup(value => value.GetReceiverIncomingBytesPerSecond(It.IsAny<string>()))
                .Returns(1024 * 1024d);
            var budgets = new Queue<IMovementTrafficBudget>(new[]
            {
                new MovementTrafficBudget(100, 10),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
            });
            var priorityScheduler = new MovementPriorityScheduler();
            var sender = new MovementBatchSender(
                network,
                new FixedSizeMovementPacketCompressor(10),
                new QueueMovementTrafficBudgetFactory(budgets),
                priorityScheduler,
                new MovementNetworkSettings(
                    100d / MovementNetworkSettings.BytesPerMiB,
                    1d));
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                broker,
                registry,
                peer.Resolve<IControllerIdProvider>(),
                sender,
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                rateController.Object,
                priorityScheduler,
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out MirrorAgent mirror));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, agent));

            handler.PollMovement(0f);
            SerializedPacketSend firstSend = Assert.Single(network.SerializedPacketSends);
            network.SerializedPacketSends.Clear();

            for (int i = 1; i <= 4; i++)
            {
                mirror.Position = new Vec3(i, 0f, 0f);
                handler.PollMovement(0.025f);
            }
            SerializedPacketSend secondSend = Assert.Single(network.SerializedPacketSends);

            Assert.NotEqual(firstSend.ControllerId, secondSend.ControllerId);
        });
    }

    [Fact]
    public void PollMovement_PartialBulkSendsRefreshEveryPeerWithinOneSecond()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            string[] recipients = { "first", "second" };
            foreach (string recipient in recipients)
                broker.Publish(this, new NetworkMissionPeerEntered(recipient, "battle"));

            peer.Resolve<ICoopMissionComponent>().AgentMovementHandler.Dispose();
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var scheduler = peer.Resolve<IMovementPriorityScheduler>();
            // At 40 Hz each refill covers 16 snapshots with a byte left over, so the next snapshot hits the shared limit.
            var sender = new MovementBatchSender(
                network,
                new FixedSizeMovementPacketCompressor(64),
                new MovementTrafficBudgetFactory(),
                scheduler,
                new MovementNetworkSettings(41_000d / MovementNetworkSettings.BytesPerMiB, 1d));
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                broker,
                registry,
                peer.Resolve<IControllerIdProvider>(),
                sender,
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                peer.Resolve<IMovementRateController>(),
                scheduler,
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>());
            handler.Configure(MovementCadenceProfile.Battle);
            Assert.True(handler.TrySetForcedBulkHz(40, out _));

            var mirrors = new List<MirrorAgent>();
            for (ushort id = 1; id <= 249; id++)
            {
                Agent agent = SpawnRider(mock);
                if (id == 1) mock.MainAgent = agent;
                Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), id, agent));
                Assert.True(AgentMirror.TryGet(agent, out var mirror));
                mirrors.Add(mirror);
            }

            for (int frame = 1; frame <= 40; frame++)
            {
                foreach (var mirror in mirrors)
                    mirror.Position = new Vec3(frame, 0f, 0f);
                handler.PollMovement(0.025f);
            }

            foreach (string recipient in recipients)
            {
                var sentIds = network.SerializedPacketSends
                    .Where(send => send.ControllerId == recipient)
                    .SelectMany(send => Assert.IsType<MovementPacket>(send.Packet).AgentIds);
                Assert.Equal(mirrors.Count, sentIds.Distinct().Count());
            }
        });
    }

    [Fact]
    public void PollMovement_BulkRotationIgnoresPriorityOnlyRouteSends()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("first", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("second", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("third", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("fourth", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            component.AgentMovementHandler.Dispose();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var rateController = new Mock<IMovementRateController>();
            rateController
                .Setup(value => value.AdvanceFrame(It.IsAny<float>()))
                .Returns(new MovementCadence(10, 10));
            rateController
                .Setup(value => value.GetReceiverCapHz(It.IsAny<string>()))
                .Returns(10);
            rateController
                .Setup(value => value.GetReceiverIncomingBytesPerSecond(It.IsAny<string>()))
                .Returns(1024 * 1024d);
            var budgets = new Queue<IMovementTrafficBudget>(new[]
            {
                new MovementTrafficBudget(1024 * 1024, 1024 * 1024),
                new MovementTrafficBudget(1024 * 1024, 20),
                new MovementTrafficBudget(1024 * 1024, 10),
                new MovementTrafficBudget(1024 * 1024, 10),
                new MovementTrafficBudget(1024 * 1024, 10),
            });
            var priorityScheduler = new MovementPriorityScheduler();
            var sender = new MovementBatchSender(
                network,
                new FixedSizeMovementPacketCompressor(10),
                new QueueMovementTrafficBudgetFactory(budgets),
                priorityScheduler,
                new MovementNetworkSettings(1d, 1d));
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                broker,
                registry,
                peer.Resolve<IControllerIdProvider>(),
                sender,
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                rateController.Object,
                priorityScheduler,
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());
            Agent mainAgent = SpawnRider(mock);
            Agent formationAgent = SpawnRider(mock);
            mock.MainAgent = mainAgent;
            Assert.True(AgentMirror.TryGet(mainAgent, out MirrorAgent mainMirror));
            Assert.True(AgentMirror.TryGet(formationAgent, out MirrorAgent formationMirror));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, mainAgent));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 2, formationAgent));

            handler.PollMovement(0f);
            Assert.Equal("first", network.DirectPacketSends[0].ControllerId);
            network.DirectPacketSends.Clear();
            mainMirror.Position = new Vec3(1f, 0f, 0f);
            formationMirror.Position = new Vec3(2f, 0f, 0f);

            handler.PollMovement(0.1f);

            Assert.Equal("second", network.DirectPacketSends[0].ControllerId);
        });
    }

    [Fact]
    public void PollMovement_SlowReceiverDoesNotThrottleFastReceiverOrLoseLatestState()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("fast", "battle"));
            broker.Publish(this, new NetworkMissionPeerEntered("slow", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, agent));
            component.AgentMovementHandler.Configure(MovementCadenceProfile.Battle);
            broker.Publish(
                this,
                new NetworkMovementReceiverCap("slow", 10, 1));

            component.AgentMovementHandler.PollMovement(0f);
            network.DirectPacketSends.Clear();
            network.NetworkSentPackets.Packets.Clear();

            for (int i = 1; i <= 4; i++)
            {
                mirror.Position = new Vec3(i, 0f, 0f);
                component.AgentMovementHandler.PollMovement(0.025f);
            }

            MovementPacket[] fastPackets = network.DirectPacketSends
                .Where(send => send.ControllerId == "fast")
                .Select(send => send.Packet)
                .OfType<MovementPacket>()
                .ToArray();
            MovementPacket slowPacket = Assert.Single(network.DirectPacketSends
                .Where(send => send.ControllerId == "slow")
                .Select(send => send.Packet)
                .OfType<MovementPacket>());

            Assert.Equal(4, fastPackets.Length);
            Assert.Equal(4f, Assert.Single(slowPacket.Agents).Position.X);
            Assert.Equal(40, component.AgentMovementHandler.MovementRate.BulkHz);
            Assert.Equal(10, component.AgentMovementHandler.MovementRate.PeerReceiverCapHz);
        });
    }

    [Theory]
    [InlineData(40, 30)]
    [InlineData(60, 40)]
    public void PollMovement_RecipientCadencePreservesNonDivisorClockPhase(
        int sourceHz,
        int receiverHz)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "owner");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("receiver", "battle"));

            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), 1, agent));
            component.AgentMovementHandler.Configure(MovementCadenceProfile.Battle);
            Assert.True(component.AgentMovementHandler.TrySetForcedBulkHz(sourceHz, out _));
            broker.Publish(
                this,
                new NetworkMovementReceiverCap("receiver", receiverHz, 1));

            component.AgentMovementHandler.PollMovement(0f);
            network.DirectPacketSends.Clear();

            float frameSeconds = 1f / sourceHz;
            for (int i = 1; i <= sourceHz; i++)
            {
                mirror.Position = new Vec3(i, 0f, 0f);
                component.AgentMovementHandler.PollMovement(frameSeconds);
            }

            int packets = network.DirectPacketSends.Count(send =>
                send.ControllerId == "receiver" && send.Packet is MovementPacket);
            Assert.Equal(receiverHz, packets);
        });
    }

    [Fact]
    public void PollMovement_SendsNonPositionalChangesAndHeartbeat()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 1, agent));

            component.AgentMovementHandler.PollMovement(0f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());

            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());

            mirror.LookDirection = new Vec3(0f, 1f, 0f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());

            network.NetworkSentPackets.Packets.Clear();
            mirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());

            network.NetworkSentPackets.Packets.Clear();
            mirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());

            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(1f);
            Assert.Single(network.NetworkSentPackets.GetPackets<MovementPacket>());
        });
    }

    [Fact]
    public void PollMovement_BatchesIncompressibleSnapshotsAndSendsEveryAgent()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var movementIds = new List<ushort>();
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            network.MaxUnreliablePayloadBytes = LiteNetP2PClient.CalculateMaxRelayPayloadBytes(
                serializer,
                "MapEvent_Created_0000",
                "76561198000000042",
                "76561198000000042",
                LiteNetP2PClient.SafeSinglePacketBytes);

            for (int i = 0; i < 125; i++)
            {
                Agent agent = SpawnRider(mock);
                Assert.True(AgentMirror.TryGet(agent, out var mirror));
                PopulateIncompressibleMovementState(mirror, i + 1);
                Guid agentId = Guid.NewGuid();
                ushort movementId = (ushort)(i + 1);
                Assert.True(registry.TryRegisterAgent(
                    "peer", agentId, movementId, agent));
                movementIds.Add(movementId);
            }

            component.AgentMovementHandler.PollMovement(0f);
            MovementPacket[] packets = network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .ToArray();
            Assert.True(packets.Length < (movementIds.Count + 2) / 3,
                $"Expected fewer than three-agent batching's 42 packets, got {packets.Length}");
            Assert.Contains(packets, packet => packet.AgentIds.Length > 3);
            AssertSerializedBatchesFitRelay(serializer, network);
            AssertSendsAreEnvelopesOrUnpacked(serializer, network);
            output.WriteLine(
                $"125 incompressible agents: {packets.Length} packets; batch sizes " +
                string.Join(",", packets.Select(packet => packet.AgentIds.Length)));

            ushort[] sentAgents = packets
                .SelectMany(packet => packet.AgentIds)
                .ToArray();
            Assert.Equal(movementIds.Count, sentAgents.Length);
            Assert.Equal(sentAgents.Length, sentAgents.Distinct().Count());
            Assert.All(movementIds, id => Assert.Contains(id, sentAgents));
        });
    }

    [Fact]
    public void PollMovement_NoCommonPayloadBudgetSendsNoPartialSnapshots()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            network.MaxUnreliablePayloadBytes = 0;

            Assert.True(registry.TryRegisterAgent(
                "peer", Guid.NewGuid(), 1, SpawnRider(mock)));

            component.AgentMovementHandler.PollMovement(0f);

            Assert.Empty(network.NetworkSentPackets.GetPackets<MovementPacket>());
            Assert.Empty(network.SerializedPacketSends);
        });
    }

    [Fact]
    public void PollMovement_RemovesDeferredNeverSentAgentStateAfterAgentBecomesInactive()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var handler = Assert.IsType<AgentMovementHandler>(component.AgentMovementHandler);
            Agent agent = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), 1, agent));
            network.MaxUnreliablePayloadBytes = 0;

            handler.PollMovement(0f);

            var recipientStates = Assert.IsAssignableFrom<IDictionary>(typeof(AgentMovementHandler)
                .GetField("recipientMovementStates", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(handler));
            object recipientState = Assert.Single(recipientStates.Values.Cast<object>());
            var pending = Assert.IsAssignableFrom<IDictionary>(recipientState.GetType()
                .GetField("MovementPendingSince", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(recipientState));
            Assert.Single(pending.Keys);

            mirror.IsActive = false;
            handler.PollMovement(0.025f);

            Assert.Empty(pending.Keys);
        });
    }

    [Fact]
    public void PollMovement_BatchesMountedSnapshotsByActualWireSize()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            network.MaxUnreliablePayloadBytes = LiteNetP2PClient.CalculateMaxRelayPayloadBytes(
                serializer,
                "MapEvent_Created_0000",
                "76561198000000042",
                "76561198000000042",
                LiteNetP2PClient.SafeSinglePacketBytes);
            var movementIds = new List<ushort>();

            for (int i = 0; i < 48; i++)
            {
                Agent mount = mock.SpawnMount();
                Assert.True(AgentMirror.TryGet(mount, out var mirror));
                PopulateIncompressibleMovementState(mirror, i + 1);
                ushort movementId = (ushort)(i + 1);
                Assert.True(registry.TryRegisterAgent(
                    "peer", Guid.NewGuid(), movementId, mount));
                movementIds.Add(movementId);
            }

            component.AgentMovementHandler.PollMovement(0f);

            MountMovementPacket[] packets = network.NetworkSentPackets
                .GetPackets<MountMovementPacket>()
                .ToArray();
            Assert.NotEmpty(packets);
            Assert.Contains(packets, packet => packet.MountIds.Length > 3);
            AssertSerializedBatchesFitRelay(serializer, network);
            AssertSendsAreEnvelopesOrUnpacked(serializer, network);
            output.WriteLine(
                $"48 incompressible mounts: {packets.Length} packets; batch sizes " +
                string.Join(",", packets.Select(packet => packet.MountIds.Length)));

            ushort[] sentMounts = packets
                .SelectMany(packet => packet.MountIds)
                .ToArray();
            Assert.Equal(movementIds.Count, sentMounts.Length);
            Assert.Equal(sentMounts.Length, sentMounts.Distinct().Count());
            Assert.All(movementIds, id => Assert.Contains(id, sentMounts));
        });
    }

    [Fact]
    public void PollMovement_ProbesForBatchGrowthOnlyOncePerScopeAndTick()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            network.MaxUnreliablePayloadBytes = LiteNetP2PClient.CalculateMaxRelayPayloadBytes(
                serializer,
                "MapEvent_Created_0000",
                "76561198000000042",
                "76561198000000042",
                LiteNetP2PClient.SafeSinglePacketBytes);
            component.AgentMovementHandler.Dispose();
            var compressor = new CountingMovementPacketCompressor(
                new FixedSizeMovementPacketCompressor(
                    (network.MaxUnreliablePayloadBytes / 4) + 1));
            using var handler = new AgentMovementHandler(
                network,
                peer.Resolve<IPacketManager>(),
                peer.Resolve<IMessageBroker>(),
                registry,
                peer.Resolve<IControllerIdProvider>(),
                new MovementBatchSender(
                    network,
                    compressor,
                    CreateTestTrafficBudget),
                peer.Resolve<IPuppetMountStateRepairer>(),
                peer.Resolve<IAgentVisualActionAccessor>(),
                peer.Resolve<IMovementRateController>(),
                peer.Resolve<IMovementPriorityScheduler>(),
                peer.Resolve<IMovementDistanceBands>(),
                peer.Resolve<IMissionContext>(),
                peer.Resolve<INavalDeckMovementProbe>(),
                peer.Resolve<ILocationNpcAuthorityState>(),
                Mock.Of<IOrderPresentationApplier>());
            var riderMirrors = new List<MirrorAgent>();

            for (int i = 0; i < 18; i++)
            {
                Agent rider = SpawnRider(mock);
                Agent mount = mock.SpawnMount(rider);
                Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
                Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
                PopulateIncompressibleMovementState(riderMirror, i + 1);
                PopulateIncompressibleMovementState(mountMirror, i + 101);
                riderMirrors.Add(riderMirror);
                Assert.True(registry.TryRegisterAgent(
                    "peer", Guid.NewGuid(), (ushort)((i * 2) + 1), rider));
                Assert.True(registry.TryRegisterAgent(
                    "peer", Guid.NewGuid(), (ushort)((i * 2) + 2), mount));
            }

            handler.PollMovement(0f);
            network.NetworkSentPackets.Packets.Clear();
            network.SerializedPacketSends.Clear();
            compressor.Reset();
            foreach (MirrorAgent mirror in riderMirrors)
                mirror.Position += new Vec3(1f, 0f, 0f);

            handler.PollMovement(0.025f);

            MovementPacket[] packets = network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .ToArray();
            Assert.True(packets.Length > 1);
            Assert.InRange(
                compressor.SerializeCalls,
                packets.Length,
                packets.Length + 1);
            AssertSerializedBatchesFitRelay(serializer, network);
        });
    }

    [Fact]
    public void PollMovement_OversizedIdentityScopeBatchesGuidFallback()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            network.MaxUnreliablePayloadBytes = LiteNetP2PClient.CalculateMaxRelayPayloadBytes(
                serializer,
                "MapEvent_Created_0000",
                "76561198000000042",
                "76561198000000042",
                LiteNetP2PClient.SafeSinglePacketBytes);
            Guid agentId = Guid.NewGuid();
            Guid mountId = Guid.NewGuid();
            var agentIds = new List<Guid> { agentId };
            string oversizedScope = CreateIncompressibleString(3000);
            Agent rider = SpawnRider(mock);
            Agent mount = mock.SpawnMount(rider);

            Assert.True(registry.TryRegisterAgent(
                "peer",
                "original-owner",
                oversizedScope,
                agentId,
                1,
                rider));
            Assert.True(registry.TryRegisterAgent(
                "peer",
                "original-owner",
                oversizedScope,
                mountId,
                2,
                mount));

            for (int i = 0; i < 11; i++)
            {
                Agent additionalRider = SpawnRider(mock);
                Assert.True(AgentMirror.TryGet(additionalRider, out var mirror));
                PopulateIncompressibleMovementState(mirror, i + 1);
                Guid additionalAgentId = Guid.NewGuid();
                Assert.True(registry.TryRegisterAgent(
                    "peer",
                    "original-owner",
                    oversizedScope,
                    additionalAgentId,
                    (ushort)(i + 3),
                    additionalRider));
                agentIds.Add(additionalAgentId);
            }

            component.AgentMovementHandler.PollMovement(0f);

            MovementPacket[] packets = network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .ToArray();
            Assert.NotEmpty(packets);
            Assert.All(packets, packet =>
            {
                Assert.Null(packet.IdentityScopeId);
                Assert.Null(packet.AgentIds);
            });
            Assert.Contains(packets, packet => packet.AgentGuids.Length > 1);
            Assert.True(packets.Length < (agentIds.Count + 2) / 3,
                $"Expected fewer than three-agent batching's {(agentIds.Count + 2) / 3} packets, " +
                $"got {packets.Length}");
            Guid[] sentAgentIds = packets.SelectMany(packet => packet.AgentGuids).ToArray();
            Assert.Equal(agentIds.Count, sentAgentIds.Length);
            Assert.Equal(sentAgentIds.Length, sentAgentIds.Distinct().Count());
            Assert.All(agentIds, id => Assert.Contains(id, sentAgentIds));

            MovementPacket mountedPacket = Assert.Single(
                packets,
                packet => packet.AgentGuids.Contains(agentId));
            int mountedAgentIndex = Array.IndexOf(mountedPacket.AgentGuids, agentId);
            AgentMountData mountData = Assert.IsType<AgentMountData>(
                mountedPacket.Agents[mountedAgentIndex].MountData);
            Assert.Equal((ushort)2, mountData.MountMovementId);
            Assert.Null(mountData.MountIdentityScopeId);
            AssertSerializedBatchesFitRelay(serializer, network);
            AssertSendsAreEnvelopesOrUnpacked(serializer, network);
        });
    }

    [Fact]
    public void PollMovement_AgentWithoutCompactIdPublishesGuid()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            Guid agentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("peer", agentId, SpawnRider(mock)));

            component.AgentMovementHandler.PollMovement(0f);

            var movement = Assert.Single(
                network.NetworkSentPackets.GetPackets<MovementPacket>());
            Assert.Equal(new[] { agentId }, movement.AgentGuids);
        });
    }

    [Fact]
    public void Lz4MovementCompression_RoundTripsRepresentativeThreeAgentPacket()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var agents = new AgentData[3];
            for (int i = 0; i < agents.Length; i++)
            {
                Agent rider = SpawnRider(mock);
                Assert.True(AgentMirror.TryGet(rider, out var mirror));
                PopulateMovementState(mirror, i + 1);
                agents[i] = new AgentData(rider);
            }

            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            var movement = new MovementPacket(
                "76561198000000042",
                new ushort[] { 1, 2, 3 },
                agents,
                senderControllerId: "76561198000000042",
                authorityRevisions: new long[] { 1, 2, 3 });

            byte[] original = serializer.Serialize(movement);
            byte[] wire = compressor.Serialize(movement);
            output.WriteLine(
                $"Three-agent movement packet: {original.Length} bytes compact, {wire.Length} bytes LZ4");

            Assert.True(wire.Length < original.Length,
                $"LZ4 envelope was {wire.Length} bytes for {original.Length} input bytes");
            IPacket envelope = serializer.Deserialize<IPacket>(wire);
            Assert.IsType<CompressedMovementPacket>(envelope);
            Assert.True(compressor.TryRestore(envelope, out var restored));

            var roundTripped = Assert.IsType<MovementPacket>(restored);
            Assert.Equal(movement.IdentityScopeId, roundTripped.IdentityScopeId);
            Assert.Equal(movement.SenderControllerId, roundTripped.SenderControllerId);
            Assert.Equal(movement.AuthorityRevisions, roundTripped.AuthorityRevisions);
            Assert.Equal(movement.AgentIds, roundTripped.AgentIds);
            Assert.Equal(movement.Agents.Length, roundTripped.Agents.Length);
            for (int i = 0; i < agents.Length; i++)
            {
                Assert.Equal(agents[i].Position, roundTripped.Agents[i].Position);
                Assert.Equal(agents[i].LookDirection, roundTripped.Agents[i].LookDirection);
            }
            Assert.All(
                roundTripped.Agents,
                agent => Assert.Equal(
                    (uint)(Agent.MovementControlFlag.Forward |
                        Agent.MovementControlFlag.TurnLeft),
                    agent.MovementFlag));
            Assert.True(wire.Length <= LiteNetP2PClient.SafeSinglePacketBytes);
        });
    }

    [Fact]
    public void ThreeMountedSnapshots_FitAndDispatchThroughRelay()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            _ = peer.Resolve<ICoopMissionComponent>();
            var packetManager = peer.Resolve<IPacketManager>();
            var ids = new ushort[3];
            var riders = new AgentData[3];
            var mounts = new AgentMountData[3];

            for (int i = 0; i < ids.Length; i++)
            {
                var rider = SpawnRider(mock);
                var mount = mock.SpawnMount(rider);
                Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
                Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
                PopulateMovementState(riderMirror, i + 1);
                PopulateMovementState(mountMirror, i + 1);
                ids[i] = (ushort)(i + 1);
                ushort mountId = (ushort)(i + 101);
                riders[i] = new AgentData(rider, mountId);
                mounts[i] = new AgentMountData(mount, mountId);
            }

            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            const string senderControllerId = "76561198000000042";
            var authorityRevisions = new long[] { 1, 2, 3 };
            peer.Resolve<IMessageBroker>().Publish(
                this, new NetworkMissionPeerEntered(senderControllerId, "movement-test"));
            var restoredRiders = Assert.IsType<MovementPacket>(
                AssertFitsAndDispatchesThroughRelay(serializer, compressor, packetManager, Server.NetPeer,
                    new MovementPacket(senderControllerId, ids, riders, senderControllerId, authorityRevisions)));
            var restoredMounts = Assert.IsType<MountMovementPacket>(
                AssertFitsAndDispatchesThroughRelay(serializer, compressor, packetManager, Server.NetPeer,
                    new MountMovementPacket(senderControllerId, ids, mounts, senderControllerId, authorityRevisions)));
            Assert.Equal(senderControllerId, restoredRiders.SenderControllerId);
            Assert.Equal(senderControllerId, restoredMounts.SenderControllerId);
            Assert.Equal(authorityRevisions, restoredRiders.AuthorityRevisions);
            Assert.Equal(authorityRevisions, restoredMounts.AuthorityRevisions);

            for (int i = 0; i < ids.Length; i++)
            {
                Assert.Equal(riders[i].Position, restoredRiders.Agents[i].Position);
                Assert.Equal(riders[i].LookDirection, restoredRiders.Agents[i].LookDirection);
                Assert.Equal(mounts[i].MountPosition, restoredMounts.Mounts[i].MountPosition);
                Assert.Equal(mounts[i].MountLookDirection, restoredMounts.Mounts[i].MountLookDirection);
            }
        });
    }

    [Fact]
    public void CompressedMovement_CountsOnReceiveUnderThePacketItCarriesWithTheWireBytes()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var ids = new ushort[3];
            var riders = new AgentData[3];
            var mounts = new AgentMountData[3];
            for (int i = 0; i < ids.Length; i++)
            {
                var rider = SpawnRider(mock);
                var mount = mock.SpawnMount(rider);
                Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
                Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
                PopulateMovementState(riderMirror, i + 1);
                PopulateMovementState(mountMirror, i + 1);
                ids[i] = (ushort)(i + 1);
                ushort mountId = (ushort)(i + 101);
                riders[i] = new AgentData(rider, mountId);
                mounts[i] = new AgentMountData(mount, mountId);
            }

            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            var recorder = new Mock<IBattleBenchmarkRecorder>();
            recorder.SetupGet(value => value.IsRecording).Returns(true);
            using var handler = new CompressedMovementPacketHandler(Mock.Of<IPacketManager>(), compressor, recorder.Object);
            const string senderControllerId = "76561198000000042";
            var revisions = new long[] { 1, 2, 3 };
            byte[] agentWire = compressor.Serialize(new MovementPacket(senderControllerId, ids, riders, senderControllerId, revisions));
            byte[] mountWire = compressor.Serialize(new MountMovementPacket(senderControllerId, ids, mounts, senderControllerId, revisions));

            foreach (byte[] wire in new[] { agentWire, mountWire })
                handler.HandlePacket(Server.NetPeer, Assert.IsType<CompressedMovementPacket>(serializer.Deserialize<IPacket>(wire)));

            recorder.Verify(value => value.RecordTypeReceived(typeof(MovementPacket), agentWire.Length), Times.Once);
            recorder.Verify(value => value.RecordTypeReceived(typeof(MountMovementPacket), mountWire.Length), Times.Once);
            recorder.Verify(value => value.RecordTypeReceived(It.IsAny<Type>(), It.IsAny<int>()), Times.Exactly(2));
        });
    }

    private static IPacket AssertFitsAndDispatchesThroughRelay(
        ProtoBufSerializer serializer,
        MovementPacketCompressor compressor,
        IPacketManager packetManager,
        NetPeer sourcePeer,
        IPacket packet)
    {
        byte[] payload = compressor.Serialize(packet);
        Assert.IsType<CompressedMovementPacket>(
            serializer.Deserialize<IPacket>(payload));
        Assert.True(payload.Length <= LiteNetP2PClient.SafeSinglePacketBytes,
            $"Direct payload was {payload.Length} bytes");

        byte[] relayBytes = serializer.Serialize(new RelayPacket(
            packet.DeliveryMethod,
            "MapEvent_Created_0000",
            "76561198000000042",
            payload));
        Assert.True(relayBytes.Length <= LiteNetP2PClient.SafeSinglePacketBytes,
            $"Relay payload was {relayBytes.Length} bytes");

        var relay = Assert.IsType<RelayPacket>(
            serializer.Deserialize<IPacket>(relayBytes));
        IPacket received = serializer.Deserialize<IPacket>(relay.Payload);

        var restoredHandler = new RecordingPacketHandler(packet.PacketType);
        packetManager.RegisterPacketHandler(restoredHandler);

        try
        {
            packetManager.HandleReceive(sourcePeer, received);

            Assert.Equal(1, restoredHandler.HandleCount);
            Assert.Same(sourcePeer, restoredHandler.SourcePeer);
            Assert.Equal(packet.GetType(), restoredHandler.Received.GetType());
            return restoredHandler.Received;
        }
        finally
        {
            packetManager.RemovePacketHandler(restoredHandler);
        }
    }

    /// <summary>A 1 MiB/s budget with a 128 KiB burst, the fixed route these traffic tests were sized for.</summary>
    private static IMovementTrafficBudget CreateTestTrafficBudget() =>
        new MovementTrafficBudget(1024 * 1024, 128 * 1024);

    private static Agent SpawnRider(MockMission mock)
    {
        return mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
    }

    private static void PollMovementWindow(
        IAgentMovementHandler handler,
        int framesPerSecond)
    {
        float elapsedSeconds = 1f / framesPerSecond;
        for (int i = 0; i < framesPerSecond; i++)
            handler.PollMovement(elapsedSeconds);
    }

    private static void PollMovementEvaluations(
        IAgentMovementHandler handler,
        MockBattleNetwork network,
        int framesPerSecond,
        int evaluations)
    {
        int targetReports = network.NetworkSentMessages
            .GetMessageCount<NetworkMovementReceiverCap>() + evaluations;
        float elapsedSeconds = 1f / framesPerSecond;
        while (network.NetworkSentMessages
            .GetMessageCount<NetworkMovementReceiverCap>() < targetReports)
        {
            handler.PollMovement(elapsedSeconds);
        }
    }

    private static void AssertSerializedBatchesFitRelay(
        ProtoBufSerializer serializer,
        MockBattleNetwork network)
    {
        Assert.NotEmpty(network.SerializedPacketSends);
        foreach (SerializedPacketSend send in network.SerializedPacketSends)
        {
            Assert.True(send.Payload.Length <= network.MaxUnreliablePayloadBytes,
                $"Direct payload was {send.Payload.Length} bytes");

            byte[] relay = serializer.Serialize(new RelayPacket(
                send.Packet.DeliveryMethod,
                "MapEvent_Created_0000",
                "76561198000000042",
                send.Payload));
            Assert.True(relay.Length <= LiteNetP2PClient.SafeSinglePacketBytes,
                $"Relay payload was {relay.Length} bytes");
        }
    }

    private static void AssertSendsAreEnvelopesOrUnpacked(
        ProtoBufSerializer serializer,
        MockBattleNetwork network)
    {
        foreach (SerializedPacketSend send in network.SerializedPacketSends)
        {
            IPacket packet = serializer.Deserialize<IPacket>(send.Payload);
            Assert.True(
                packet is CompressedMovementPacket or
                    MovementPacket { PackedSnapshots: null } or
                    MountMovementPacket { PackedSnapshots: null },
                "Expected a compressed envelope or unpacked movement snapshots.");
        }
    }

    private static void PopulateIncompressibleMovementState(MirrorAgent mirror, int seed)
    {
        uint state = unchecked((uint)(seed * 747796405) + 2891336453u);
        mirror.Position = new Vec3(
            NextFloat(ref state, 10000f),
            NextFloat(ref state, 10000f),
            NextFloat(ref state, 10000f));
        mirror.InputVector = new Vec2(
            NextFloat(ref state, 1f),
            NextFloat(ref state, 1f));
        mirror.LookDirection = new Vec3(
            NextFloat(ref state, 1f),
            NextFloat(ref state, 1f),
            NextFloat(ref state, 1f));
        mirror.MovementDirection = new Vec2(
            NextFloat(ref state, 1f),
            NextFloat(ref state, 1f));
        mirror.RealGlobalVelocity = new Vec3(
            NextFloat(ref state, 100f),
            NextFloat(ref state, 100f),
            NextFloat(ref state, 100f));
        mirror.Action0Flags = (AnimFlags)Next(ref state);
        mirror.Action1Flags = (AnimFlags)Next(ref state);
        mirror.Action0Progress = NextFloat(ref state, 1f);
        mirror.Action1Progress = NextFloat(ref state, 1f);
        mirror.Action0Index = unchecked((int)Next(ref state));
        mirror.Action1Index = unchecked((int)Next(ref state));
    }

    private static float NextFloat(ref uint state, float magnitude)
    {
        return (((Next(ref state) / (float)uint.MaxValue) * 2f) - 1f) * magnitude;
    }

    private static uint Next(ref uint state)
    {
        state = unchecked((state * 1664525u) + 1013904223u);
        return state;
    }

    internal static string CreateIncompressibleString(int length)
    {
        var characters = new char[length];
        uint state = 0x9E3779B9u;
        for (int i = 0; i < characters.Length; i++)
            characters[i] = (char)('!' + (Next(ref state) % 94));
        return new string(characters);
    }

    private sealed class QueueMovementTrafficBudgetFactory : IMovementTrafficBudgetFactory
    {
        private readonly Queue<IMovementTrafficBudget> budgets;

        public QueueMovementTrafficBudgetFactory(Queue<IMovementTrafficBudget> budgets)
        {
            this.budgets = budgets;
        }

        public IMovementTrafficBudget Create(double bytesPerSecond, int burstBytes) =>
            budgets.Dequeue();
    }

    private sealed class FixedSizeMovementPacketCompressor : IMovementPacketCompressor
    {
        private readonly int bytesPerSnapshot;

        public FixedSizeMovementPacketCompressor(int bytesPerSnapshot)
        {
            this.bytesPerSnapshot = bytesPerSnapshot;
        }

        public byte[] Serialize(IPacket packet)
        {
            int snapshots = packet switch
            {
                MovementPacket movement => movement.Agents?.Length ?? 0,
                MountMovementPacket movement => movement.Mounts?.Length ?? 0,
                _ => 1,
            };
            return new byte[Math.Max(1, snapshots) * bytesPerSnapshot];
        }

        public bool TryRestore(IPacket packet, out IPacket restored)
        {
            restored = packet;
            return true;
        }

        public int GetSerializedLength(CompressedMovementPacket packet) => throw new NotSupportedException();
    }

    private sealed class CountingMovementPacketCompressor : IMovementPacketCompressor
    {
        private readonly IMovementPacketCompressor inner;

        public int SerializeCalls { get; private set; }

        public CountingMovementPacketCompressor(IMovementPacketCompressor inner)
        {
            this.inner = inner;
        }

        public byte[] Serialize(IPacket packet)
        {
            SerializeCalls++;
            return inner.Serialize(packet);
        }

        public bool TryRestore(IPacket packet, out IPacket restored)
        {
            return inner.TryRestore(packet, out restored);
        }

        public int GetSerializedLength(CompressedMovementPacket packet) => inner.GetSerializedLength(packet);

        public void Reset()
        {
            SerializeCalls = 0;
        }
    }

    private sealed class FixedBulkSendCostMovementRateController : IMovementRateController
    {
        private readonly IMovementRateController inner;
        private readonly double bulkSendMillisecondsPerPoll;

        public MovementRateSnapshot Snapshot => inner.Snapshot;

        public FixedBulkSendCostMovementRateController(
            IMovementRateController inner,
            double bulkSendMillisecondsPerPoll)
        {
            this.inner = inner;
            this.bulkSendMillisecondsPerPoll = bulkSendMillisecondsPerPoll;
        }

        public void Configure(MovementCadenceProfile profile) =>
            inner.Configure(profile);

        public MovementCadence AdvanceFrame(float elapsedSeconds) =>
            inner.AdvanceFrame(elapsedSeconds);

        public void ReportPopulation(
            int activeAgents,
            int locallyControlledAgents) =>
            inner.ReportPopulation(activeAgents, locallyControlledAgents);

        public void ReportSend(
            double elapsedMilliseconds,
            MovementTrafficFrame traffic,
            bool includesAuthoritativeAgents) =>
            inner.ReportSend(
                includesAuthoritativeAgents
                    ? bulkSendMillisecondsPerPoll
                    : 0d,
                traffic,
                includesAuthoritativeAgents);

        public void ReportRecipientBulkSend(string controllerId) =>
            inner.ReportRecipientBulkSend(controllerId);

        public void ReportReceive(
            double queueMilliseconds,
            double applyMilliseconds,
            int snapshots) =>
            inner.ReportReceive(queueMilliseconds, applyMilliseconds, snapshots);

        public int GetReceiverCapHz(string controllerId) =>
            inner.GetReceiverCapHz(controllerId);

        public double GetReceiverIncomingBytesPerSecond(string controllerId) =>
            inner.GetReceiverIncomingBytesPerSecond(controllerId);

        public bool TryGetReceiverFocusAgentId(string controllerId, out Guid agentId) =>
            inner.TryGetReceiverFocusAgentId(controllerId, out agentId);

        public void SetLocalFocusAgent(Guid? agentId) =>
            inner.SetLocalFocusAgent(agentId);

        public bool TrySetForcedBulkHz(int? hz, out string error) =>
            inner.TrySetForcedBulkHz(hz, out error);

        public bool TrySetForcedReceiverCapHz(int? hz, out string error) =>
            inner.TrySetForcedReceiverCapHz(hz, out error);

        public void Dispose()
        {
            inner.Dispose();
        }
    }

    private static void PopulateMovementState(MirrorAgent mirror, int multiplier)
    {
        mirror.Position = new Vec3(1024.25f * multiplier, -2048.5f * multiplier, 512.75f * multiplier);
        mirror.InputVector = new Vec2(0.75f, -0.5f);
        mirror.LookDirection = new Vec3(-0.25f, 0.5f, 0.75f);
        mirror.MovementDirection = new Vec2(-0.75f, 0.5f);
        mirror.MovementFlags =
            Agent.MovementControlFlag.Forward |
            Agent.MovementControlFlag.TurnLeft |
            Agent.MovementControlFlag.DefendUp;
        mirror.RealGlobalVelocity = new Vec3(123.25f, -456.5f, 789.75f);
        mirror.PrimaryWieldedItemIndex = EquipmentIndex.Weapon3;
        mirror.OffhandWieldedItemIndex = EquipmentIndex.Weapon2;
        mirror.Action0Flags = (AnimFlags)ulong.MaxValue;
        mirror.Action1Flags = (AnimFlags)ulong.MaxValue;
        mirror.Action0Progress = 0.75f;
        mirror.Action1Progress = 0.5f;
        mirror.Action0Index = -1;
        mirror.Action1Index = -1;
    }


    private sealed class RecordingPacketHandler : IPacketHandler
    {
        public PacketType PacketType { get; }
        public int HandleCount { get; private set; }
        public NetPeer SourcePeer { get; private set; } = null!;
        public IPacket Received { get; private set; } = null!;

        public RecordingPacketHandler(PacketType packetType)
        {
            PacketType = packetType;
        }

        public void Dispose()
        {
        }

        public void HandlePacket(NetPeer peer, IPacket packet)
        {
            HandleCount++;
            SourcePeer = peer;
            Received = packet;
        }
    }
}
