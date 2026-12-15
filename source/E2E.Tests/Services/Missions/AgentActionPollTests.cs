using System;
using System.Linq;
using Common;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class AgentActionPollTests : MissionTestEnvironment
{
    public AgentActionPollTests(ITestOutputHelper output) : base(output, 1) { }

    [Fact]
    public void PollActionsAfterNativeTick_ReusesTheAgentBufferAndEmptiesItAfterEachPoll()
    {
        RunScenario((mission, registry, handler, network) =>
        {
            Guid id = Guid.Empty;
            for (int i = 0; i < 3; i++)
                Spawn(mission, registry, out _, out id);

            handler.PollActionsAfterNativeTick();
            var first = handler.GetPollState(id);
            handler.PollActionsAfterNativeTick();
            var second = handler.GetPollState(id);

            // A buffer that was never filled stays at capacity 0, so this also fails if the poll goes back to a copy.
            Assert.True(first.PolledAgentsCapacity >= 3, $"capacity was {first.PolledAgentsCapacity}");
            Assert.Equal(0, first.PolledAgentsRetained);
            Assert.Equal(first, second);
        });
    }

    [Fact]
    public void RemovedAgent_DropsItsActionState_WhileAnAuthorityRoundTripKeepsTheSequence()
    {
        RunScenario((mission, registry, handler, network) =>
        {
            Spawn(mission, registry, out _, out Guid removedId);
            Spawn(mission, registry, out MirrorAgent moved, out Guid movedId);
            moved.Action0Index = 1001;
            moved.Action0CodeType = Agent.ActionCodeType.ReleaseMelee;
            handler.PollActionsAfterNativeTick();
            long firstSequence = SentSequence(network, movedId);
            Assert.True(handler.GetPollState(removedId).HasLocalState);

            Assert.True(registry.RemoveAgent(removedId));
            Assert.True(registry.TryTransferAuthority("other", movedId));
            handler.PollActionsAfterNativeTick();
            Assert.True(registry.TryTransferAuthority("peer", movedId));
            GameThread.Run(() => { }, blocking: true);

            Assert.False(handler.GetPollState(removedId).HasLocalState);
            network.NetworkSentPackets.Packets.Clear();
            moved.Action0Index = 1002;
            handler.PollActionsAfterNativeTick();
            Assert.Equal(firstSequence + 1, SentSequence(network, movedId));
        });
    }

    private static long SentSequence(MockBattleNetwork network, Guid agentId)
    {
        AgentActionPacket packet = Assert.Single(network.NetworkSentPackets.GetPackets<AgentActionPacket>());
        return packet.Sequences[Array.IndexOf(packet.AgentIds, agentId)];
    }

    private static Agent Spawn(MockMission mission, INetworkAgentRegistry registry, out MirrorAgent mirror, out Guid id)
    {
        Agent agent = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
            .Controller(AgentControllerType.AI));
        Assert.True(AgentMirror.TryGet(agent, out mirror));
        id = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent("peer", id, agent));
        return agent;
    }

    private void RunScenario(Action<MockMission, INetworkAgentRegistry, AgentActionHandler, MockBattleNetwork> scenario)
    {
        using var fixture = new MissionEngineFixture();
        EnvironmentInstance instance = Clients.First();
        SetControllerId(instance, "peer");
        instance.Call(() =>
        {
            MockMission mission = fixture.CreateMission(instance);
            var component = instance.Resolve<ICoopMissionComponent>();
            scenario(
                mission,
                component.AgentRegistry,
                Assert.IsType<AgentActionHandler>(component.AgentActionHandler),
                instance.Resolve<MockBattleNetwork>());
        });
    }
}
