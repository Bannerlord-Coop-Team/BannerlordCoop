using System;
using System.Collections.Generic;
using System.Linq;
using Coop.Api.Messaging;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Common.Network;
using Common.Network.Session;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using LiteNetLib;
using Missions;
using Missions.Agents;
using Missions.Battles;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class BattleInstanceLifecycleTests : MissionTestEnvironment
{
    public BattleInstanceLifecycleTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void RoutedSurvivor_IsReportedAfterRegistryRemoval()
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            // AgentRoutReporter only reports a rout from a running battle.
            Mission.Current.CurrentState = Mission.State.Continuing;
            var session = new BattleSession(client.Resolve<IControllerIdProvider>(), client.Resolve<IBattleHostRegistry>());
            Assert.True(session.TryBegin(mapEventId));
            var registry = client.Resolve<INetworkAgentRegistry>();
            var component = new Mock<ICoopMissionComponent>();
            component.SetupGet(value => value.AgentRegistry).Returns(registry);
            var broker = client.Resolve<IMessageBroker>();
            using var lifecycle = new BattleInstanceLifecycle(client.Resolve<IBattleNetwork>(), client.Resolve<INetwork>(),
                broker, client.ObjectManager, component.Object, new RecordingWorldItemRegistry(), session,
                client.Resolve<IMissionContext>());
            using var reporter = new AgentRoutReporter(client.Resolve<IBattleNetwork>(), broker, component.Object,
                session, new CasualtyAttributionMap(), lifecycle);
            var character = (CharacterObject)Game.Current.PlayerTroop;
            var origin = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(77), "routed-party");
            var agent = Mission.Current.SpawnAgent(new AgentBuildData(character)
                .Controller(AgentControllerType.AI).TroopOrigin(origin));
            agent.Health = 37f;
            var agentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("A", agentId, agent));
            broker.Publish(this, new BattleAgentRouted(agent));
            Assert.False(registry.TryGetAgentInfo(agentId, out _));
            lifecycle.Leave(wasRetreat: true);
            var report = ProtoBuf.Serializer.DeepClone(client.NetworkSentMessages
                .GetMessages<NetworkBattleTroopHealth>().Single());
            Assert.Equal(mapEventId, report.MapEventId);
            Assert.Equal(37f, report.Survivors[77]);
            Assert.Equal(37f, report.RoutedSurvivors[77]);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WithdrawnAdoptedSurvivor_IsIncludedOnceInRequestedHolderSnapshot(bool promoted, bool collected)
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var hosts = client.Resolve<IBattleHostRegistry>();
            hosts.Set(mapEventId, new BattleHostAssignment(promoted ? "B" : "A", Array.Empty<string>(), 1));
            var session = new BattleSession(client.Resolve<IControllerIdProvider>(), hosts);
            Assert.True(session.TryBegin(mapEventId));
            var registry = client.Resolve<INetworkAgentRegistry>();
            var component = new Mock<ICoopMissionComponent>();
            component.SetupGet(value => value.AgentRegistry).Returns(registry);
            var broker = client.Resolve<IMessageBroker>();
            using var lifecycle = new BattleInstanceLifecycle(client.Resolve<IBattleNetwork>(), client.Resolve<INetwork>(),
                broker, client.ObjectManager, component.Object, new RecordingWorldItemRegistry(), session,
                client.Resolve<IMissionContext>());
            var character = (CharacterObject)Game.Current.PlayerTroop;
            var origin = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(77), "withdrawn-party");
            var agent = Mission.Current.SpawnAgent(new AgentBuildData(character)
                .Controller(AgentControllerType.AI).TroopOrigin(origin));
            agent.Health = 37f;
            var agentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", agentId, agent));
            if (!promoted) Assert.True(registry.TryTransferAuthority("A", agentId));
            lifecycle.RecordWithdrawnHealth(agent);
            registry.RemoveAgent(agentId);
            if (collected) broker.Publish(this, new NetworkBattleTroopHealthCollected(mapEventId, new[] { "withdrawn-party" }));
            if (promoted) hosts.Set(mapEventId, new BattleHostAssignment("A", Array.Empty<string>(), 2));
            var snapshotId = Guid.NewGuid();
            broker.Publish(this, new NetworkRequestBattleTroopHealth(mapEventId, new[] { "withdrawn-party" }, snapshotId));
            var report = ProtoBuf.Serializer.DeepClone(client.NetworkSentMessages
                .GetMessages<NetworkBattleTroopHealth>().Single());
            Assert.Equal(snapshotId, report.SnapshotId);
            if (collected)
            {
                Assert.True(report.Survivors == null || report.Survivors.Count == 0);
                Assert.True(report.RoutedSurvivors == null || report.RoutedSurvivors.Count == 0);
                return;
            }
            Assert.Equal(37f, report.Survivors[77]);
            Assert.Equal(37f, report.RoutedSurvivors[77]);
            broker.Publish(this, new NetworkRequestBattleTroopHealth(mapEventId, new[] { "withdrawn-party" }, Guid.NewGuid()));
            var next = client.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>().Last();
            Assert.Empty(next.Survivors);
            Assert.Empty(next.RoutedSurvivors);
            Assert.Equal(37f, report.Survivors[77]);
        });
    }

    [Fact]
    [Trait("Requirement", "BR-054")]
    public void Leave_ClearsLocalMissionMembershipBeforeReentry()
    {
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();

        client.Call(() =>
        {
            var broker = client.Resolve<IMessageBroker>();
            var context = client.Resolve<IMissionContext>();
            broker.Publish(this, new NetworkMissionPeerEntered("B", mapEventId));
            Assert.Contains("B", context.ControllersInMission);

            var session = new BattleSession(
                client.Resolve<IControllerIdProvider>(),
                client.Resolve<IBattleHostRegistry>());
            session.TryBegin(mapEventId);
            var worldItemRegistry = new RecordingWorldItemRegistry();
            var agentRegistry = new Mock<INetworkAgentRegistry>();
            agentRegistry.Setup(registry => registry.GetControllerIds()).Returns(Array.Empty<string>());
            var missionComponent = new Mock<ICoopMissionComponent>();
            missionComponent.SetupGet(component => component.AgentRegistry).Returns(agentRegistry.Object);

            using var lifecycle = new BattleInstanceLifecycle(
                client.Resolve<IBattleNetwork>(),
                client.Resolve<INetwork>(),
                broker,
                objectManager: null,
                coopMissionComponent: missionComponent.Object,
                worldItemRegistry: worldItemRegistry,
                session: session,
                missionContext: context);

            lifecycle.Leave(wasRetreat: false);

            Assert.Empty(context.ControllersInMission);
            agentRegistry.Verify(registry => registry.Clear(), Times.Once);
            Assert.Equal(1, worldItemRegistry.ClearCalls);
        });
    }

    /// <summary>#2987: the server ends only the start that the entry names.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    public void Entry_NamesTheStartItCameFromAndLeavingForgetsIt()
    {
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();
        var start = Guid.NewGuid();

        client.Call(() =>
        {
            var broker = client.Resolve<IMessageBroker>();
            var context = client.Resolve<IMissionContext>();
            var session = new BattleSession(
                client.Resolve<IControllerIdProvider>(),
                client.Resolve<IBattleHostRegistry>());
            var agentRegistry = new Mock<INetworkAgentRegistry>();
            agentRegistry.Setup(registry => registry.GetControllerIds()).Returns(Array.Empty<string>());
            var missionComponent = new Mock<ICoopMissionComponent>();
            missionComponent.SetupGet(component => component.AgentRegistry).Returns(agentRegistry.Object);

            using var lifecycle = new BattleInstanceLifecycle(
                Mock.Of<IBattleNetwork>(),
                client.Resolve<INetwork>(),
                broker,
                client.ObjectManager,
                coopMissionComponent: missionComponent.Object,
                worldItemRegistry: new RecordingWorldItemRegistry(),
                session: session,
                missionContext: context);

            broker.Publish(this, new BattleMissionOpening(start));
            broker.Publish(this, new PlayerEnteredBattle(client.GetRegisteredObject<MapEvent>(mapEventId)));
            Assert.Equal(start, Assert.Single(client.NetworkSentMessages.GetMessages<NetworkMissionEntered>()).StartReservationId);

            lifecycle.Leave(wasRetreat: false);
            Assert.Equal(Guid.Empty, context.StartReservationId);
        });
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void Leave_SendsRetreatSignalOnlyForUnresolvedRetreat(bool wasRetreat, int expectedRetreatMessages)
    {
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();

        client.Call(() =>
        {
            var session = new BattleSession(
                client.Resolve<IControllerIdProvider>(),
                client.Resolve<IBattleHostRegistry>());
            Assert.True(session.TryBegin(mapEventId));
            var agentRegistry = new Mock<INetworkAgentRegistry>();
            agentRegistry.Setup(registry => registry.GetControllerIds()).Returns(Array.Empty<string>());
            var missionComponent = new Mock<ICoopMissionComponent>();
            missionComponent.SetupGet(component => component.AgentRegistry).Returns(agentRegistry.Object);

            using var lifecycle = new BattleInstanceLifecycle(
                client.Resolve<IBattleNetwork>(),
                client.Resolve<INetwork>(),
                client.Resolve<IMessageBroker>(),
                objectManager: null,
                coopMissionComponent: missionComponent.Object,
                worldItemRegistry: new RecordingWorldItemRegistry(),
                session: session,
                missionContext: client.Resolve<IMissionContext>());

            lifecycle.Leave(wasRetreat);

            Assert.Equal(expectedRetreatMessages,
                client.NetworkSentMessages.GetMessageCount<NetworkBattleRetreated>());
            Assert.Equal(1, client.NetworkSentMessages.GetMessageCount<NetworkMissionLeft>());
            agentRegistry.Verify(registry => registry.Clear(), Times.Once);
        });
    }

    [Fact]
    public void RejectedUpdateStream_LeavesTheBattleAndClearsRemoteAuthority()
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();

        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.Shell.CurrentState = Mission.State.Continuing;
            var controller = client.Resolve<CoopBattleController>();
            controller.Mission = mission.Shell;
            mission.Shell.MissionBehaviors.Add(controller);
            Assert.True(controller.Session.TryBegin(mapEventId));

            var broker = client.Resolve<IMessageBroker>();
            var resultLogic = new BattleResultReadyLogic(controller.ResultCommitter, controller.SiegeEngineStateReporter,
                broker, controller.Session, controller.Deployment, client.Resolve<INetwork>());
            mission.Shell.AddMissionBehavior(resultLogic);
            var context = client.Resolve<IMissionContext>();
            broker.Publish(Server.NetPeer, new NetworkMissionPeerEntered("B", mapEventId, 0, Guid.NewGuid()));

            var registry = controller.MissionComponent.AgentRegistry;
            var puppet = mission.Shell.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            var agentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", agentId, puppet));

            context.MarkUpdateStreamIncomplete("B");
            Assert.True(context.IsUpdateStreamIncomplete("B"));
            controller.OnPreMissionTick(0f);
            Assert.Equal(mapEventId, Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleRetreated>()).InstanceId);
            Assert.True(mission.EndMissionCalled);

            // The headless engine records EndMission. Drive the behavior callbacks native teardown calls next.
            controller.OnEndMissionInternal();
            resultLogic.OnEndMissionInternal();
            var leave = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkMissionLeft>());
            Assert.Equal(mapEventId, leave.InstanceId);
            Assert.Equal("A", leave.ControllerId);
            Assert.Empty(context.ControllersInMission);
            Assert.False(context.HasIncompleteUpdateStreams);
            Assert.False(registry.TryGetAgentInfo(agentId, out _));
        });
    }

    private sealed class RecordingWorldItemRegistry : INetworkWorldItemRegistry
    {
        public int ClearCalls { get; private set; }

        public Guid GetOrCreateId(SpawnedItemEntity item) => throw new NotSupportedException();
        public bool TryGetId(SpawnedItemEntity item, out Guid itemId) => throw new NotSupportedException();
        public void Register(Guid itemId, SpawnedItemEntity item) => throw new NotSupportedException();
        public bool TryGet(Guid itemId, out SpawnedItemEntity item) => throw new NotSupportedException();
        public IReadOnlyDictionary<Guid, SpawnedItemEntity> GetAll() => throw new NotSupportedException();
        public void Remove(Guid itemId) => throw new NotSupportedException();

        public void Clear()
        {
            ClearCalls++;
        }
    }
}
