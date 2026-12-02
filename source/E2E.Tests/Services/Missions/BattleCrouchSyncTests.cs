using Common;
using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises crouch changes through the serialized battle action stream.</summary>
public class BattleCrouchSyncTests : MissionTestEnvironment
{
    public BattleCrouchSyncTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrouchAndStandWithoutAnActionChangeReachTheObserver(bool dismountArrivesLate)
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");
        var agentId = Guid.NewGuid();
        const string battleId = "crouch-test";
        ICoopMissionComponent ownerComponent = null!;
        ICoopMissionComponent observerComponent = null!;
        MirrorAgent ownerMirror = null!;
        MirrorAgent puppetMirror = null!;

        observer.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, observer, battleId);
            observerComponent = observer.Resolve<ICoopMissionComponent>();
            observer.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("owner", battleId));
            Agent puppet = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            if (dismountArrivesLate) mission.SpawnMount(puppet);
            Assert.True(observerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, puppet));
            Assert.True(AgentMirror.TryGet(puppet, out puppetMirror));
        });
        owner.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, owner, battleId);
            ownerComponent = owner.Resolve<ICoopMissionComponent>();
            owner.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("observer", battleId));
            Agent player = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.Player));
            Assert.True(ownerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, player));
            Assert.True(AgentMirror.TryGet(player, out ownerMirror));
            ownerComponent.AgentActionHandler.PollActionsAfterNativeTick();
        });

        VerifyTransition(crouching: true, Agent.EventControlFlag.Crouch);
        VerifyTransition(crouching: false, Agent.EventControlFlag.Stand);

        void VerifyTransition(bool crouching, Agent.EventControlFlag expected)
        {
            owner.Call(() =>
            {
                var sent = owner.Resolve<MockBattleNetwork>().NetworkSentPackets;
                sent.Packets.Clear();
                ownerMirror.CrouchMode = crouching;
                var actions = ownerComponent.AgentActionHandler;
                actions.PollActionsAfterNativeTick();
                actions.PollActionsAfterNativeTick();
                Assert.Single(sent.GetPackets<AgentActionPacket>());
            });
            if (crouching && dismountArrivesLate)
            {
                observer.Call(() =>
                {
                    GameThread.Run(() => { }, blocking: true);
                    Assert.NotNull(puppetMirror.MountAgent);
                    Assert.Equal(Agent.EventControlFlag.None, puppetMirror.EventControlFlags);
                });
                owner.Call(() =>
                {
                    ownerComponent.AgentMovementHandler.PollMovement(0f);
                    Assert.Single(owner.Resolve<MockBattleNetwork>().NetworkSentPackets.GetPackets<MovementPacket>());
                });
            }

            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                observerComponent.AgentActionHandler.ApplyRemoteGuardStates();
                Assert.Null(puppetMirror.MountAgent);
                Assert.Equal(expected, puppetMirror.EventControlFlags);
                // The headless agent does not run the native tick that consumes this event.
                puppetMirror.CrouchMode = crouching;
                puppetMirror.EventControlFlags = Agent.EventControlFlag.None;
            });
        }
    }
}
