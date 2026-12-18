using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using HarmonyLib;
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
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class ArmyDeploymentTests : MissionTestEnvironment
{
    public ArmyDeploymentTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Theory]
    [InlineData("B", "C")]
    [InlineData("C", "B")]
    public void HostOrdersClaimsAcrossFilterChangesAndRejectsMovesFromBeforeReset(string first, string last)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var peers = new Dictionary<string, int> { ["A"] = 0, ["B"] = 2, ["C"] = 3 };
        var army = new BattleArmy("A", peers.Keys.ToArray(), Array.Empty<string>());
        var ids = peers.Keys.ToDictionary(id => id, _ => Guid.NewGuid());
        var controllers = new List<CoopBattleController>();
        foreach (var index in peers.Values)
        {
            var client = clients[index];
            client.Call(() =>
            {
                CreateConnectedMission(fixture, client, battleId);
                controllers.Add(client.Resolve<CoopBattleController>());
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                if (index != 2)
                    client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
            });
        }

        void Send<T>(string sender, T message) where T : IMessage
        {
            var peer = clients[peers[sender]];
            peer.Call(() =>
            {
                if (sender == "B") peer.Resolve<IMessageBroker>().Publish(this, message);
                else peer.Resolve<MockBattleNetwork>().Send("B", message);
            });
        }

        var npc = Guid.NewGuid();
        void Layout(int revision, int generation, params FormationFilterType[] filters) =>
            Send("A", new NetworkArmyDeployment(battleId, "A", revision, new[]
            {
                new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation, filters, npc),
                new ArmyFormation(1, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation),
            }));

        void Claim(string who, int slot, int generation = 0) =>
            Send(who, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim(who, ids[who], slot, generation, true)));

        NetworkArmyPlan Latest() => clients[0].InternalMessages.GetMessages<NetworkArmyPlan>().Last();

        Layout(1, 0);
        clients[2].Call(() => clients[2].Resolve<IMessageBroker>().Publish(this,
            new NetworkBattleHostAssigned(battleId, "B", new[] { "A", "C" }, 1)));
        Assert.Equal(1, Latest().Layout.Revision);
        Claim(first, 0);
        Layout(2, 0, FormationFilterType.HighTier);
        Assert.Equal(ids[first], Assert.Single(Latest().Claims).AgentId);
        Assert.Equal(FormationFilterType.HighTier, Assert.Single(Latest().Layout.Formations[0].Filters));
        Claim(last, 0);
        Assert.Equal(Guid.Empty, Latest().Layout.Formations[0].Captain);
        Claim(first, -1);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        Claim(first, 1);
        Assert.Equal(2, Latest().Claims.Length);
        Layout(3, 1);
        Assert.Empty(Latest().Claims ?? Array.Empty<ArmyClaim>());
        Claim(last, 0, 1);
        int revision = Latest().Revision;
        Claim(first, 0);
        Assert.Equal(revision, Latest().Revision);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        GC.KeepAlive(controllers);
    }

    [Fact]
    public void LeaderSplitsIdenticalRecruitsAcrossPartiesWithoutRevealingThemToOpponent()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds, heroIds) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var members = new[] { 0, 2, 3 };
        var partyKeys = new string[clients.Length];
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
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
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(playerId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[2], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyIds[2], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("B"));
                var mission = missions[i] = CreateConnectedMission(fixture, client, battleId);
                mission.PlayerTeam = i == 1 ? mission.DefenderTeam : mission.AttackerTeam;
                battles[i] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
            });
        }

        foreach (int i in members)
        {
            var client = clients[i];
            client.Call(() =>
            {
                var mission = missions[i];
                var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
                var entries = new List<TroopReserveEntry> { new(17, characterId, 0), new(18, characterId, 0) };
                if (i == 2) entries.Add(new TroopReserveEntry(19, playerId, 0));
                supplier.SetReserve(new[] { new PartyReserve(partyKeys[i], 0, entries.ToArray(), isReceiverPlayerParty: true) },
                    sideTotal: 7, playerOwnedParties: 3, authoritativeBattleSize: 1000);
                foreach (var origin in supplier.SupplyTroops(entries.Count))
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
                Assert.Equal(7, missions[i].Agents.Count);
                battles[i].Deployment.ArmyDeployment.OpenLayout();
            });

        clients[0].Call(() =>
        {
            battles[0].OnMissionTick(0f);
            Assert.Equal(1, Assert.Single(clients[0].Resolve<MockBattleNetwork>().NetworkSentMessages
                .GetMessages<NetworkArmyDeployment>()).Revision);
            var registry = clients[0].Resolve<INetworkAgentRegistry>();
            foreach (var agent in missions[0].Agents)
            {
                Assert.True(registry.TryGetAgentInfo(agent, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(agent.Origin);
                int slot = origin.UniqueSeed == 17 ? 0 : 1;
                expected.Add(info.AgentId, (origin.MapEventPartyId, origin.UniqueSeed, slot));
                agent.Formation = missions[0].PlayerTeam.GetFormation((FormationClass)slot).Shell;
                clients[0].Resolve<IMessageBroker>().Publish(this, new BattleAgentFormationChanged(agent));
            }
            battles[0].OnMissionTick(0f);
        });

        Assert.Equal(7, expected.Values.Distinct().Count());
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
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyPlan>());
        }
    }
}

public class ArmyDeploymentPatchTests
{
    [Fact]
    public void ArmyControlsPatchTheInstalledOrderOfBattleMethods()
    {
        var category = Assert.Single(MissionModule.CreatePatchCategoryRegistrations(),
            registration => registration.Category == MissionModule.ArmyPatchCategory);
        var harmony = new Harmony($"{nameof(ArmyDeploymentPatchTests)}.{Guid.NewGuid()}");
        try
        {
            category.Apply(harmony);
            var target = AccessTools.Method(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAutoDeploy));
            Assert.Single(Harmony.GetPatchInfo(target).Prefixes, patch => patch.owner == harmony.Id);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
