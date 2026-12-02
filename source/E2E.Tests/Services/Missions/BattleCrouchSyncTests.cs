using Common.Util;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises crouch changes through the serialized battle action stream.</summary>
public class BattleCrouchSyncTests : MissionTestEnvironment
{
    public BattleCrouchSyncTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void CrouchAndStandWithoutAnActionChangeReachTheObserver()
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");
        var agentId = Guid.NewGuid();
        const string battleId = "crouch-test";
        MirrorAgent ownerMirror = null!;
        MirrorAgent puppetMirror = null!;

        observer.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, observer, battleId);
            var component = observer.Resolve<ICoopMissionComponent>();
            Agent puppet = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            Assert.True(component.AgentRegistry.TryRegisterAgent("owner", agentId, puppet));
            Assert.True(AgentMirror.TryGet(puppet, out puppetMirror));
        });
        owner.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, owner, battleId);
            var component = owner.Resolve<ICoopMissionComponent>();
            Agent player = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.Player));
            Assert.True(component.AgentRegistry.TryRegisterAgent("owner", agentId, player));
            Assert.True(AgentMirror.TryGet(player, out ownerMirror));
            component.AgentActionHandler.PollActionsAfterNativeTick();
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
                var actions = owner.Resolve<ICoopMissionComponent>().AgentActionHandler;
                actions.PollActionsAfterNativeTick();
                actions.PollActionsAfterNativeTick();
                Assert.Single(sent.GetPackets<AgentActionPacket>());
            });
            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                Assert.Equal(expected, puppetMirror.EventControlFlags);
                // The headless agent does not run the native tick that consumes this event.
                puppetMirror.CrouchMode = crouching;
                puppetMirror.EventControlFlags = Agent.EventControlFlag.None;
            });
        }
    }
}
