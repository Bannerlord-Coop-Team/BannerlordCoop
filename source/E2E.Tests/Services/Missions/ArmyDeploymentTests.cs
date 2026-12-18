using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class ArmyDeploymentTests : MissionTestEnvironment
{
    public ArmyDeploymentTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Fact]
    public void LeaderSplitsIdenticalRecruitsAcrossPartiesWithoutRevealingThemToOpponent()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var members = new[] { 0, 2, 3 };
        var partyKeys = new string[clients.Length];
        var characterId = CreateRegisteredObject<CharacterObject>();
        var battles = new CoopBattleController[clients.Length];
        var missions = new MockMission[clients.Length];
        Server.Call(() =>
        {
            foreach (int i in members)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[i], out var party));
                var entry = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
                Assert.True(Server.ObjectManager.TryGetId(entry, out partyKeys[i]));
            }
        });
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, members.Select(i => partyKeys[i]).ToArray());
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            client.Call(() =>
            {
                var mission = missions[i] = CreateConnectedMission(fixture, client, battleId);
                mission.PlayerTeam = i == 1 ? mission.DefenderTeam : mission.AttackerTeam;
                battles[i] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
            });
        }

        foreach (int i in members)
        {
            var client = clients[i];
            client.Call(() =>
            {
                var mission = missions[i];
                var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
                var entries = new[] { new TroopReserveEntry(17, characterId, 0), new TroopReserveEntry(18, characterId, 0) };
                supplier.SetReserve(new[] { new PartyReserve(partyKeys[i], 0, entries, isReceiverPlayerParty: true) },
                    sideTotal: 6, playerOwnedParties: 3, authoritativeBattleSize: 1000);
                foreach (var origin in supplier.SupplyTroops(2))
                {
                    var agent = mission.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                        .Team(mission.PlayerTeam.Shell).Controller(AgentControllerType.AI));
                    agent.Formation = mission.PlayerTeam.GetFormation(FormationClass.Infantry).Shell;
                    client.Resolve<IMessageBroker>().Publish(this, new AgentSpawnedInBattle(agent));
                }
                battles[i].OnMissionTick(0f);
            });
        }

        var expected = new Dictionary<Guid, (string Party, int Seed, int Slot)>();
        foreach (int i in members)
            clients[i].Call(() =>
            {
                Assert.True(battles[i].Deployment.ArmyDeployment.IsRosterReady);
                Assert.Equal(6, missions[i].Agents.Count);
                battles[i].Deployment.ArmyDeployment.OpenLayout();
            });

        clients[0].Call(() =>
        {
            battles[0].OnMissionTick(0f);
            Assert.Equal(1, Assert.Single(clients[0].Resolve<MockBattleNetwork>().NetworkSentMessages
                .GetMessages<NetworkArmyDeployment>().Distinct()).Revision);
            var registry = clients[0].Resolve<INetworkAgentRegistry>();
            foreach (var agent in missions[0].Agents)
            {
                Assert.True(registry.TryGetAgentInfo(agent, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(agent.Origin);
                int slot = origin.UniqueSeed - 17;
                expected.Add(info.AgentId, (origin.MapEventPartyId, origin.UniqueSeed, slot));
                agent.Formation = missions[0].PlayerTeam.GetFormation((FormationClass)slot).Shell;
                clients[0].Resolve<IMessageBroker>().Publish(this, new BattleAgentFormationChanged(agent));
            }
            battles[0].OnMissionTick(0f);
        });

        Assert.Equal(6, expected.Values.Distinct().Count());
        foreach (int i in members.Skip(1))
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                foreach (var pair in expected)
                {
                    Assert.True(registry.TryGetAgentInfo(pair.Key, out var info));
                    var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                    Assert.Same(missions[i].PlayerTeam.Shell, info.Agent.Team);
                    Assert.Equal(pair.Value, (origin.MapEventPartyId, origin.UniqueSeed, (int)info.Agent.Formation.FormationIndex));
                }
            });
        foreach (int i in new[] { 1, 4 })
        {
            Assert.Null(battles[i].Deployment.ArmyDeployment.Army);
            Assert.Empty(missions[i].Agents);
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyDeployment>());
        }
    }
}
