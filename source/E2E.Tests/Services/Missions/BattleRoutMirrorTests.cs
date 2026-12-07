using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using Common;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Data;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.DotNet;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Regression coverage for peer-side battle rout application.</summary>
public class BattleRoutMirrorTests : MissionTestEnvironment
{
    public BattleRoutMirrorTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void RoutBeforeRegistration_AppliesWhenPendingRoutsDrain()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var agentId = Guid.NewGuid();
        Agent peerAgent = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            broker.Publish(this, new NetworkBattleAgentRouted(agentId));
            applier.DrainPendingRouts();

            peerAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("owner", agentId, peerAgent));

            applier.DrainPendingRouts();
            Assert.False(registry.TryGetAgentInfo(agentId, out _));
        });

        Assert.True(AgentMirror.TryGet(peerAgent, out var agentMirror));
        Assert.False(agentMirror.IsActive);
        Assert.False(agentMirror.WasKilled);
    }

    [Fact]
    public void FleeingBeforeRegistration_AppliesWhenPendingRoutsDrain()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var agentId = Guid.NewGuid();
        Agent peerAgent = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            applier.DrainPendingRouts();

            peerAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            peerAgent.Formation = mock.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            Assert.True(registry.TryRegisterAgent("owner", agentId, peerAgent));

            applier.DrainPendingRouts();

            Assert.True(peerAgent.IsRunningAway);
            Assert.Equal(1, mock.AgentFleeingCalls);
            Assert.Same(peerAgent, mock.LastFleeingAgent);
            Assert.True(AgentMirror.TryGet(peerAgent, out var agentMirror));
            Assert.Equal(1, agentMirror.OnFleeingCalls);
            Assert.Null(agentMirror.Formation);
            Assert.True(registry.TryGetAgentInfo(agentId, out _));
        });

        Assert.True(AgentMirror.TryGet(peerAgent, out var agentMirror));
        Assert.True(agentMirror.IsActive);
        Assert.False(agentMirror.WasKilled);
    }

    [Fact]
    public void RoutOfASeatedPuppet_ReleasesItsStationBeforeTheFade()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var agentId = Guid.NewGuid();
        Agent peerAgent = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            peerAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("owner", agentId, peerAgent));
            peerAgent.UseGameObject(MissionTestObjects.CreateStandingPoint());
            Assert.NotNull(peerAgent.CurrentlyUsedGameObject);

            broker.Publish(this, new NetworkBattleAgentRouted(agentId));
            applier.DrainPendingRouts();
        });

        Assert.True(AgentMirror.TryGet(peerAgent, out var agentMirror));
        Assert.Null(agentMirror.CurrentlyUsedGameObject);
        Assert.False(agentMirror.IsActive);
        Assert.False(agentMirror.WasKilled);
    }

    [Fact]
    public void DirectFleeingCallback_BroadcastsOwnedPanicAndKeepsAnIndependentClear()
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");

        string missionInstanceId = Guid.NewGuid().ToString();
        var ownedId = Guid.NewGuid();
        observer.Call(() => CreateConnectedMission(fixture, observer, missionInstanceId));

        owner.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, owner, missionInstanceId);
            var controller = owner.Resolve<CoopBattleController>();
            Assert.True(controller.Session.TryBegin(missionInstanceId));
            Assert.True(controller.Deployment.OnLocalDeploymentFinished());
            var registry = owner.Resolve<INetworkAgentRegistry>();

            var ownedAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.AI).Team(mock.DefenderTeam.Shell));
            ownedAgent.Formation = mock.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            Assert.True(registry.TryRegisterAgent("owner", ownedId, ownedAgent));

            var remoteAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("remote", Guid.NewGuid(), remoteAgent));

            InCoopBattle(() =>
            {
                controller.OnAgentFleeing(ownedAgent);
                ownedAgent.Formation = null;
                controller.OnAgentFleeing(remoteAgent);
                controller.OnMissionTick(0f);
            });
        });

        Assert.Equal(ownedId, Assert.Single(observer.InternalMessages.GetMessages<NetworkBattleAgentFleeing>()).AgentId);
        var update = Assert.Single(observer.InternalMessages.GetMessages<NetworkBattleAgentFormations>().SelectMany(message => message.Agents));
        Assert.Equal(ownedId, update.AgentId);
        Assert.Equal(-1, update.FormationIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedFleeingSend_StillReplicatesTheNativeFormationClear(bool failRegroup)
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        SetControllerId(owner, "owner");
        string instanceId = Guid.NewGuid().ToString();
        var agentId = Guid.NewGuid();

        owner.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, owner, instanceId);
            var controller = owner.Resolve<CoopBattleController>();
            Assert.True(controller.Session.TryBegin(instanceId));
            Assert.True(controller.Deployment.OnLocalDeploymentFinished());
            mission.Shell.MissionBehaviors.Add(controller);
            var agent = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.AI).Team(mission.DefenderTeam.Shell));
            Assert.True(owner.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, agent));

            var network = owner.Resolve<MockBattleNetwork>();
            Type failedMessageType = failRegroup ? typeof(NetworkBattleAgentFormations) : typeof(NetworkBattleAgentFleeing);
            bool sendFailed = false;
            network.BeforeMessageBroadcast = message =>
            {
                if (sendFailed || message.GetType() != failedMessageType) return;
                sendFailed = true;
                throw new InvalidOperationException("Injected fleeing send failure");
            };

            InCoopBattle(() =>
            {
                agent.Formation = mission.DefenderTeam.GetFormation(FormationClass.Ranged).Shell;
                mission.Shell.OnAgentFleeing(agent);
                Assert.True(sendFailed);
                Assert.Null(agent.Formation);
                controller.OnMissionTick(0f);
            });

            Assert.Empty(network.NetworkSentMessages.GetMessages<NetworkBattleAgentFleeing>());
            var updates = network.NetworkSentMessages.GetMessages<NetworkBattleAgentFormations>().SelectMany(message => message.Agents);
            Assert.Equal(agentId, Assert.Single(updates, update => update.FormationIndex == -1).AgentId);
        });
    }

    [Fact]
    public void Panic_SendsThePendingRegroupFirst_AndSkipsOnlyItsOwnFormationClear()
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");

        string instanceId = Guid.NewGuid().ToString();
        var panickedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        MockMission observerMission = null!;
        Agent puppet = null!;
        observer.Call(() =>
        {
            observerMission = CreateConnectedMission(fixture, observer, instanceId);
            var controller = observer.Resolve<CoopBattleController>();
            Assert.True(controller.Session.TryBegin(instanceId));
            observerMission.Shell.MissionBehaviors.Add(controller);
            puppet = observerMission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None).Team(observerMission.DefenderTeam.Shell));
            puppet.Formation = observerMission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            Assert.True(observer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", panickedId, puppet));
        });

        BattleSpawnGate.BeginBattle(instanceId);
        try
        {
            owner.Call(() =>
            {
                var mission = CreateConnectedMission(fixture, owner, instanceId);
                var controller = owner.Resolve<CoopBattleController>();
                Assert.True(controller.Session.TryBegin(instanceId));
                Assert.True(controller.Deployment.OnLocalDeploymentFinished());
                mission.Shell.MissionBehaviors.Add(controller);
                var registry = owner.Resolve<INetworkAgentRegistry>();
                var infantry = mission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
                var ranged = mission.DefenderTeam.GetFormation(FormationClass.Ranged).Shell;

                Agent CreateFormedAgent(Guid id)
                {
                    var agent = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                        .Controller(AgentControllerType.AI).Team(mission.DefenderTeam.Shell));
                    agent.Formation = infantry;
                    Assert.True(registry.TryRegisterAgent("owner", id, agent));
                    return agent;
                }

                var panicked = CreateFormedAgent(panickedId);
                var other = CreateFormedAgent(otherId);
                other.Formation = ranged;
                panicked.Formation = ranged;

                mission.Shell.OnAgentFleeing(panicked);
                Assert.Null(panicked.Formation);

                other.Formation = null;
                controller.OnMissionTick(0f);
            });

            Assert.Equal(panickedId, Assert.Single(observer.InternalMessages.GetMessages<NetworkBattleAgentFleeing>()).AgentId);
            var formations = observer.InternalMessages.GetMessages<NetworkBattleAgentFormations>()
                .SelectMany(message => message.Agents).ToArray();
            Assert.Equal((int)FormationClass.Ranged, Assert.Single(formations, data => data.AgentId == panickedId).FormationIndex);
            Assert.Equal(-1, Assert.Single(formations, data => data.AgentId == otherId).FormationIndex);

            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                Assert.Equal(1, observerMission.AgentFleeingCalls);
                Assert.Same(observerMission.DefenderTeam.GetFormation(FormationClass.Ranged).Shell, observerMission.LastFleeingFormation);
                Assert.Null(puppet.Formation);
                Assert.True(puppet.IsRunningAway);
            });
        }
        finally
        {
            BattleSpawnGate.EndBattle();
        }
    }

    // Goes through the real native entry point, since a team AI retreat reaches the flag no other way.
    [Fact]
    public void NativeRetreat_ReachesPeers_FlagOnly_AndStopRetreatingClearsIt()
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");

        string missionInstanceId = Guid.NewGuid().ToString();
        var agentId = Guid.NewGuid();
        Agent puppet = null!;
        MockMission observerMission = null!;
        CoopBattleController observerController = null!;
        observer.Call(() =>
        {
            observerMission = CreateConnectedMission(fixture, observer, missionInstanceId);
            observerController = observer.Resolve<CoopBattleController>();
            puppet = observerMission.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            puppet.Formation = observerMission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            Assert.True(observer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, puppet));
        });

        Agent ownedAgent = null!;
        CoopBattleController ownerController = null!;
        owner.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, owner, missionInstanceId);
            ownerController = owner.Resolve<CoopBattleController>();
            ownerController.Session.TryBegin(missionInstanceId);
            ownedAgent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.AI));
            Assert.True(owner.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, ownedAgent));

            InvokeNativeRetreatCallback(ownedAgent, true);
            Assert.True(ownedAgent.IsRunningAway);
            InvokeNativeRetreatCallback(ownedAgent, true);
            FlushGameThread(ownerController);
        });

        Assert.Equal(1, observer.InternalMessages.GetMessageCount<NetworkBattleAgentRetreatState>());
        observer.Call(() =>
        {
            GameThread.Run(() => { }, blocking: true);
            Assert.True(puppet.IsRunningAway);
            Assert.Equal(0, observerMission.AgentFleeingCalls);
            Assert.True(AgentMirror.TryGet(puppet, out var agentMirror));
            Assert.NotNull(agentMirror.Formation);
        });

        // StopRetreating's native half can't run here, so it is disabled; the patches on it still run.
        owner.Call(() =>
        {
            InCoopBattle(ownedAgent.StopRetreating);
            FlushGameThread(ownerController);
        }, new[] { AccessTools.Method(typeof(Agent), nameof(Agent.StopRetreating)) });

        Assert.Equal(2, observer.InternalMessages.GetMessageCount<NetworkBattleAgentRetreatState>());
        observer.Call(() =>
        {
            GameThread.Run(() => { }, blocking: true);
            Assert.False(puppet.IsRunningAway);
        });

        GC.KeepAlive(ownerController);
        GC.KeepAlive(observerController);
    }

    [Fact]
    public void RallyRightAfterAuthorityTransfer_ReachesPeers()
    {
        using var fixture = new MissionEngineFixture();
        var adopter = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(adopter, "adopter");
        SetControllerId(observer, "observer");

        string missionInstanceId = Guid.NewGuid().ToString();
        var agentId = Guid.NewGuid();
        CoopBattleController observerController = null!;
        observer.Call(() =>
        {
            CreateConnectedMission(fixture, observer, missionInstanceId);
            observerController = observer.Resolve<CoopBattleController>();
        });

        adopter.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, adopter, missionInstanceId);
            var controller = adopter.Resolve<CoopBattleController>();
            var registry = adopter.Resolve<INetworkAgentRegistry>();
            controller.Session.TryBegin(missionInstanceId);

            // A fleeing puppet of the previous owner, as every peer last heard it.
            var agent = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("previous-owner", agentId, agent));
            adopter.Resolve<IMessageBroker>().Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 0));
            GameThread.Run(() => { }, blocking: true);
            Assert.True(agent.IsRunningAway);
            Assert.True(registry.TryTransferAuthority("adopter", agentId));

            InvokeNativeRetreatCallback(agent, false);
            FlushGameThread(controller);
            GC.KeepAlive(controller);
        });

        var state = Assert.Single(observer.InternalMessages.GetMessages<NetworkBattleAgentRetreatState>());
        Assert.Equal(agentId, state.AgentId);
        Assert.False(state.IsRunningAway);
        Assert.Equal(1, state.AuthorityRevision);
        GC.KeepAlive(observerController);
    }

    [Fact]
    public void AuthorityRefresh_AppliesTheNewOwnersFlag_WithoutFleeingSideEffects()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        var agentId = Guid.NewGuid();
        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, Guid.NewGuid().ToString());
            var controller = observer.Resolve<CoopBattleController>();
            var broker = observer.Resolve<IMessageBroker>();
            var puppet = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(observer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("previous-owner", agentId, puppet));
            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 0));
            GameThread.Run(() => { }, blocking: true);
            Assert.True(puppet.IsRunningAway);

            var refresh = new BattleAgentSpawnData(
                agentId,
                "character",
                default,
                BattleSideEnum.Defender,
                100f,
                "adopter",
                "party",
                1,
                new Equipment(),
                new BodyProperties(),
                new MissionEquipmentData(new()),
                originalOwnerControllerId: "previous-owner",
                movementScopeId: "previous-owner",
                isRunningAway: false,
                authorityRevision: 1);
            broker.Publish(this, new NetworkSpawnBattleAgents(new[] { refresh }));
            GameThread.Run(() => { }, blocking: true);

            Assert.False(puppet.IsRunningAway);
            Assert.Equal(0, mock.AgentFleeingCalls);
            GC.KeepAlive(controller);
        });
    }

    // The flag was buffered before the puppet registered, so only the revision says the adopter's refresh is newer.
    [Fact]
    public void AuthorityRefresh_RetiresAnOlderBufferedFlag()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, Guid.NewGuid().ToString());
            var controller = observer.Resolve<CoopBattleController>();
            var broker = observer.Resolve<IMessageBroker>();
            var agentId = Guid.NewGuid();
            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 0));
            GameThread.Run(() => { }, blocking: true);

            var puppet = RegisterPreviousOwnersPuppet(observer, mock, agentId);
            PublishAuthorityRefresh(broker, agentId, isRunningAway: false, authorityRevision: 1);
            Assert.False(puppet.IsRunningAway);

            controller.OnMissionTick(1f);

            Assert.False(puppet.IsRunningAway);
            GC.KeepAlive(controller);
        });
    }

    // Two senders share no ordering, so the previous owner's last message can land after its successor's refresh.
    [Fact]
    public void PreviousOwnersFlag_ArrivingAfterTheAuthorityRefresh_IsIgnored()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, Guid.NewGuid().ToString());
            var controller = observer.Resolve<CoopBattleController>();
            var broker = observer.Resolve<IMessageBroker>();
            var agentId = Guid.NewGuid();
            var puppet = RegisterPreviousOwnersPuppet(observer, mock, agentId);
            PublishAuthorityRefresh(broker, agentId, isRunningAway: false, authorityRevision: 1);

            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 0));
            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            GameThread.Run(() => { }, blocking: true);
            controller.OnMissionTick(1f);

            Assert.False(puppet.IsRunningAway);
            Assert.Equal(0, mock.AgentFleeingCalls);
            GC.KeepAlive(controller);
        });
    }

    // The other side of the refresh's boundary: a transition from an authority this client hasn't reached yet still counts.
    [Fact]
    public void AuthorityRefresh_KeepsANewerBufferedFlag_UntilItsAuthorityArrives()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, Guid.NewGuid().ToString());
            var controller = observer.Resolve<CoopBattleController>();
            var broker = observer.Resolve<IMessageBroker>();
            var agentId = Guid.NewGuid();
            var puppet = RegisterPreviousOwnersPuppet(observer, mock, agentId);

            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 2));
            GameThread.Run(() => { }, blocking: true);
            PublishAuthorityRefresh(broker, agentId, isRunningAway: false, authorityRevision: 1);
            controller.OnMissionTick(1f);
            Assert.False(puppet.IsRunningAway);

            Assert.True(observer.Resolve<INetworkAgentRegistry>().TryTransferAuthority("later-owner", agentId, 2));
            controller.OnMissionTick(1f);

            Assert.True(puppet.IsRunningAway);
            GC.KeepAlive(controller);
        });
    }

    // One sender's stream is ordered, so its snapshot replaces a flag it sent earlier at that revision, but not its panic.
    [Fact]
    public void AuthorityRefresh_ReplacesAnEarlierFlagOfItsOwnRevision_AndKeepsThePanic()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, Guid.NewGuid().ToString());
            var controller = observer.Resolve<CoopBattleController>();
            var broker = observer.Resolve<IMessageBroker>();
            var agentId = Guid.NewGuid();
            var puppet = RegisterPreviousOwnersPuppet(observer, mock, agentId);

            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 1));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(0, mock.AgentFleeingCalls);

            PublishAuthorityRefresh(broker, agentId, isRunningAway: false, authorityRevision: 1);
            controller.OnMissionTick(1f);

            Assert.False(puppet.IsRunningAway);
            Assert.Equal(1, mock.AgentFleeingCalls);
            GC.KeepAlive(controller);
        });
    }

    // A panic the owner announced after a rally has to win, whichever order the two buffers happen to drain in.
    [Fact]
    public void BufferedRallyThenPanic_LeavesThePuppetRunningAway()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            var agentId = Guid.NewGuid();
            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, false, 0));
            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            GameThread.Run(() => { }, blocking: true);

            var puppet = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(peer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, puppet));
            applier.DrainPendingRouts();

            Assert.True(puppet.IsRunningAway);
            Assert.Equal(1, mock.AgentFleeingCalls);
        });
    }

    // The puppet registers between the two messages, so the newer one applies directly while the older is still buffered.
    [Fact]
    public void DirectlyAppliedPanic_RetiresAnOlderBufferedRally()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            var agentId = Guid.NewGuid();
            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, false, 0));
            GameThread.Run(() => { }, blocking: true);

            var puppet = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(peer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, puppet));
            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            GameThread.Run(() => { }, blocking: true);
            applier.DrainPendingRouts();

            Assert.True(puppet.IsRunningAway);
        });
    }

    [Fact]
    public void PanicAfterTeamAiRetreat_RunsItsSideEffectsOnce_AndAgainAfterARally()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            var agentId = Guid.NewGuid();
            var puppet = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            puppet.Formation = mock.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            Assert.True(peer.Resolve<INetworkAgentRegistry>().TryRegisterAgent("owner", agentId, puppet));

            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, true, 0));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(0, mock.AgentFleeingCalls);
            Assert.True(AgentMirror.TryGet(puppet, out var agentMirror));
            Assert.NotNull(agentMirror.Formation);

            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(1, mock.AgentFleeingCalls);
            Assert.Null(agentMirror.Formation);

            broker.Publish(this, new NetworkBattleAgentRetreatState(agentId, false, 0));
            broker.Publish(this, new NetworkBattleAgentFleeing(agentId, 0));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(2, mock.AgentFleeingCalls);
            Assert.True(puppet.IsRunningAway);
        });
    }

    [Fact]
    public void RetreatStateBeforeRegistration_AppliesTheLatestWhenPendingRoutsDrain()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetRoutApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                new BattleAgentFader());

            var runningAwayId = Guid.NewGuid();
            var ralliedId = Guid.NewGuid();
            broker.Publish(this, new NetworkBattleAgentRetreatState(runningAwayId, true, 0));
            broker.Publish(this, new NetworkBattleAgentRetreatState(ralliedId, true, 0));
            broker.Publish(this, new NetworkBattleAgentRetreatState(ralliedId, false, 0));
            GameThread.Run(() => { }, blocking: true);

            var runningAway = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            var rallied = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("owner", runningAwayId, runningAway));
            Assert.True(registry.TryRegisterAgent("owner", ralliedId, rallied));

            applier.DrainPendingRouts();

            Assert.True(runningAway.IsRunningAway);
            Assert.False(rallied.IsRunningAway);
        });
    }

    // A fleeing or fighting puppet the previous owner registered at revision 0.
    private static Agent RegisterPreviousOwnersPuppet(EnvironmentInstance instance, MockMission mission, Guid agentId)
    {
        var puppet = mission.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Assert.True(instance.Resolve<INetworkAgentRegistry>().TryRegisterAgent("previous-owner", agentId, puppet));
        return puppet;
    }

    // Delivers the snapshot an adopter broadcasts as the agent's new owner.
    private void PublishAuthorityRefresh(IMessageBroker broker, Guid agentId, bool isRunningAway, long authorityRevision)
    {
        var refresh = new BattleAgentSpawnData(
            agentId,
            "character",
            default,
            BattleSideEnum.Defender,
            100f,
            "adopter",
            "party",
            1,
            new Equipment(),
            new BodyProperties(),
            new MissionEquipmentData(new()),
            originalOwnerControllerId: "previous-owner",
            movementScopeId: "previous-owner",
            isRunningAway: isRunningAway,
            authorityRevision: authorityRevision);
        broker.Publish(this, new NetworkSpawnBattleAgents(new[] { refresh }));
        GameThread.Run(() => { }, blocking: true);
    }

    // Calls the generated dispatcher native reaches, which resolves the agent from the engine's managed object table.
    private static void InvokeNativeRetreatCallback(Agent agent, bool isRetreating)
    {
        int objectId = RegisterNativeObject(agent);
        var dispatcher = Assembly.Load("TaleWorlds.MountAndBlade.AutoGenerated")
            .GetType("ManagedCallbacks.CoreCallbacksGenerated")
            .GetMethod("Agent_SetAgentAIPerformingRetreatBehavior", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        // Harmony compiles the patched dispatcher before this fixture shims Agent.Mission, so it reads the real property.
        AccessTools.Property(typeof(Agent), nameof(Agent.Mission)).SetValue(agent, Mission.Current);
        InCoopBattle(() => dispatcher.Invoke(null, new object[] { objectId, isRetreating }));
    }

    // The retreat patches only publish while a coop battle is active.
    private static void InCoopBattle(Action action)
    {
        BattleSpawnGate.BeginBattle("rout-mirror-test");
        try
        {
            action();
        }
        finally
        {
            BattleSpawnGate.EndBattle();
        }
    }

    private static int RegisterNativeObject(Agent agent)
    {
        var objectIdField = AccessTools.Field(typeof(DotNetObject), "_objectId");
        var references = (IDictionary)AccessTools.Field(typeof(DotNetObject), "DotnetObjectReferences").GetValue(null);
        int objectId = (int)objectIdField.GetValue(agent);
        if (objectId != 0 && references.Contains(objectId)) return objectId;

        objectId = int.MaxValue - Interlocked.Increment(ref nextNativeObjectOffset);
        objectIdField.SetValue(agent, objectId);
        var counterType = AccessTools.Inner(typeof(DotNetObject), "DotNetObjectReferenceCounter");
        object counter = Activator.CreateInstance(counterType);
        AccessTools.Field(counterType, "DotNetObject").SetValue(counter, agent);
        references[objectId] = counter;
        return objectId;
    }

    // Runs what the patches marshalled, then a tick, so a send that needs either one is counted.
    private static void FlushGameThread(CoopBattleController controller)
    {
        GameThread.Run(() => { }, blocking: true);
        controller.OnMissionTick(1f);
    }

    private static int nextNativeObjectOffset;
}
