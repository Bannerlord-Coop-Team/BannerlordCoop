using Common;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Moq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class SiegeWallsRetreatSyncTests : MissionTestEnvironment
{
    public SiegeWallsRetreatSyncTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void LastDefenderRetreats_HostAndPeerEndWallsTogetherWithoutVictory()
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        var peer = Clients.Last();
        SetControllerId(host, "host");
        SetControllerId(peer, "peer");
        var fixedClock = new[] { AccessTools.Method(typeof(MBCommon), nameof(MBCommon.GetTotalMissionTime)) };
        var instanceId = Guid.NewGuid().ToString();
        var firstDefender = Guid.NewGuid();
        var lastDefender = Guid.NewGuid();
        const float reinforcementInterval = 10f;
        const float retreatWait = reinforcementInterval + 3f;

        host.Call(() => SetUpWalls(host, AgentControllerType.AI), fixedClock);
        peer.Call(() => SetUpWalls(peer, AgentControllerType.None), fixedClock);

        RetreatOnHost(firstDefender);
        const float lastStand = retreatWait + 1f;
        CheckBothWalls(lastStand, ended: false);

        RetreatOnHost(lastDefender);
        CheckBothWalls(lastStand + retreatWait, ended: false);
        CheckBothWalls(lastStand + retreatWait + 0.5f, ended: true);

        void SetUpWalls(EnvironmentInstance client, AgentControllerType controller)
        {
            var mission = CreateConnectedMission(fixture, client, instanceId);
            client.Resolve<IBattleHostRegistry>().Set(instanceId, new BattleHostAssignment("host", new[] { "peer" }));
            client.Resolve<CoopBattleController>().Session.TryBegin(instanceId);
            var attackers = mission.AddTeam(BattleSideEnum.Attacker);
            var defenders = mission.AddTeam(BattleSideEnum.Defender);
            mission.PlayerTeam = mission.AttackerTeam;
            mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Team(attackers).Controller(AgentControllerType.Player));

            var spawner = new Mock<IMissionAgentSpawnLogic>();
            spawner.Setup(logic => logic.GetReinforcementInterval(BattleSideEnum.Defender)).Returns(reinforcementInterval);
            var end = new CoopSiegeWallsEndLogic(defenderTroopsForPullBack: 1) { Mission = mission.Shell };
            mission.Shell.MissionBehaviors.Add(end);
            end.OnBehaviorInitialize();
            end._missionAgentSpawnLogic = spawner.Object;
            end.ChangeCanCheckForEndCondition(true);

            var registry = client.Resolve<INetworkAgentRegistry>();
            foreach (var id in new[] { firstDefender, lastDefender })
            {
                var defender = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                    .Team(defenders).Controller(controller));
                Assert.True(registry.TryRegisterAgent("host", id, defender));
            }

            var routed = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Team(defenders).Controller(controller));
            Assert.True(AgentMirror.TryGet(routed, out var mirror));
            mirror.IsActive = false;
            end.OnAgentRemoved(routed, null, AgentState.Routed, default);
        }

        void RetreatOnHost(Guid agentId)
        {
            host.Call(() =>
            {
                Assert.True(host.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(agentId, out var info));
                info.Agent.IsRunningAway = true;
                host.Resolve<IMessageBroker>().Publish(info.Agent, new BattleAgentRetreatChanged(info.Agent, true));
            });
        }

        void CheckBothWalls(float time, bool ended)
        {
            foreach (var client in Clients)
            {
                client.Call(() =>
                {
                    GameThread.Run(() => { }, blocking: true);
                    Assert.True(MockMission.ForShell(Mission.Current, out var mission));
                    mission.CurrentTime = time;
                    var end = mission.Shell.GetMissionBehavior<CoopSiegeWallsEndLogic>();
                    end._checkRetreatingTimer = new BasicMissionTimer();
                    end.OnMissionTick(0.1f);
                    MissionResult result = null!;
                    var missionEnded = end.MissionEnded(ref result);
                    if (!ended)
                    {
                        Assert.False(missionEnded);
                        return;
                    }

                    Assert.True(missionEnded, $"{(client == host ? "Host" : "Peer")} still fighting at {time}s");
                    Assert.Equal(BattleState.DefenderPullBack, result.BattleState);
                    Assert.False(result.PlayerVictory);
                    Assert.False(result.PlayerDefeated);
                    Assert.False(result.EnemyRetreated);
                }, fixedClock);
            }
        }
    }
}
