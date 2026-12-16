using Autofac;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Moq;
using System.Collections;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// K5: a naval battle fields a promoted host's recovered reserve on its hulls, so it takes the reinforcement fielder's queued
/// migration recovery instead of the land spawn path, minus troops a late replay already brought in and parties that left
/// this host's reserve scope. It also covers which team each recovered troop joins (#2506).
/// </summary>
public class ReinforcementFielderMigrationReserveTests : MissionTestEnvironment
{
    public ReinforcementFielderMigrationReserveTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ControllerFielder_FieldsRecoveredTroopsOnTheTeamFromTheControllersResolver()
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var partyId = CreateRegisteredObject<MobileParty>();
        var client = Clients.First();
        client.Call(() =>
        {
            const BattleSideEnum side = BattleSideEnum.Defender;
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.AttackerTeam;
            var mainTeam = mission.AddTeam(side);
            var resolvedTeam = mission.AddTeam(side);
            var teams = new Mock<IBattleTeamResolver>();
            teams.Setup(resolver => resolver.ResolveReinforcementTeam(mainTeam, It.IsAny<IAgentOriginBase>()))
                .Returns(resolvedTeam);
            var controller = client.Container.Resolve<CoopBattleController>(
                new TypedParameter(typeof(IBattleTeamResolver), teams.Object));
            var fielder = (ReinforcementFielder)controller.Context.ReinforcementFielder;
            var party = client.GetRegisteredObject<MobileParty>(partyId);
            var origin = new CoopAgentOrigin((CharacterObject)Game.Current.PlayerTroop, party.Party, 0, null,
                new UniqueTroopDescriptor(1), "ally");
            var supplier = new CoopTroopSupplier("M1", side, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve("ally", 1, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
            QueueRecovery(fielder, supplier, side, "ally", new[] { origin });

            fielder.FieldRecoverySide(side, 1, new Dictionary<Formation, bool>(), sideSpawnsHorses: false);

            Assert.Same(resolvedTeam, Assert.Single(mission.Agents, agent => agent.Origin == origin).Team);
        });
    }

    [Theory]
    [InlineData(1, false, 1)]
    [InlineData(0, true, 0)]
    public void RecoveryBatch_ChargesAnAllyFormationOnlyWhenItWasEmpty(int troopsAlreadyInFormation, bool expectCharge,
        int expectedKeptAllyOrders)
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var partyId = CreateRegisteredObject<MobileParty>();
        var client = Clients.First();
        client.Call(() =>
        {
            const BattleSideEnum side = BattleSideEnum.Attacker;
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.AttackerTeam;
            var mainTeam = mission.AddTeam(side);
            var allyTeam = mission.AddTeam(side);
            var soldier = (CharacterObject)Game.Current.PlayerTroop;
            var allyFormation = mission.AttackerAllyTeam.GetFormation(soldier.GetFormationClass());
            // A mock formation skips the constructor that ties it to its team.
            AccessTools.Field(typeof(Formation), nameof(Formation.Team)).SetValue(allyFormation.Shell, allyTeam);
            for (int i = 0; i < troopsAlreadyInFormation; i++)
                mission.SpawnAgent(new AgentBuildData(soldier).Team(allyTeam)).Formation = allyFormation.Shell;
            var teams = new Mock<IBattleTeamResolver>();
            teams.Setup(resolver => resolver.ResolveReinforcementTeam(mainTeam, It.IsAny<IAgentOriginBase>()))
                .Returns(allyTeam);
            var controller = client.Container.Resolve<CoopBattleController>(
                new TypedParameter(typeof(IBattleTeamResolver), teams.Object));
            var fielder = (ReinforcementFielder)controller.Context.ReinforcementFielder;
            var party = client.GetRegisteredObject<MobileParty>(partyId);
            var origin = new CoopAgentOrigin(soldier, party.Party, 0, null, new UniqueTroopDescriptor(1), "ally");
            var supplier = new CoopTroopSupplier("M1", side, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve("ally", 1, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
            QueueRecovery(fielder, supplier, side, "ally", new[] { origin });
            var joinedFormations = new Dictionary<Formation, bool>();

            fielder.FieldRecoverySide(side, 1, joinedFormations, sideSpawnsHorses: false);
            ReinforcementFielder.ChargeFormations(joinedFormations, out _, out _, out var keptAllyOrders, out _);

            Assert.Same(allyFormation.Shell, Assert.Single(mission.Agents, agent => agent.Origin == origin).Formation);
            Assert.Equal(expectCharge, allyFormation.MovementOrderSet);
            Assert.Equal(expectCharge, allyFormation.IsAIControlled);
            Assert.Equal(expectedKeptAllyOrders, keptAllyOrders);
        });
    }

    [Fact]
    public void FieldRecoverySide_SeparatesIndependentAlliesFromPlayerAndArmyTroops()
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var armyId = CreateRegisteredObject<Army>();
        var memberId = CreateRegisteredObject<MobileParty>();
        var allyId = CreateRegisteredObject<MobileParty>();
        var client = Clients.First();
        client.Call(() =>
        {
            const BattleSideEnum side = BattleSideEnum.Attacker;
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.AttackerTeam;
            var playerTeam = mission.AddTeam(side);
            var allyTeam = mission.AddTeam(side);
            var army = client.GetRegisteredObject<Army>(armyId);
            var player = army.LeaderParty;
            var member = client.GetRegisteredObject<MobileParty>(memberId);
            var ally = client.GetRegisteredObject<MobileParty>(allyId);
            member._army = army;
            member._attachedTo = player;
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = player;
            try
            {
                var budget = new BattleAgentBudget();
                using var fielder = CreateFielder(client, new AgentFormationAssigner(), new CasualtyAttributionMap(), budget);
                var soldier = (CharacterObject)Game.Current.PlayerTroop;
                var own = new CoopAgentOrigin(soldier, player.Party, 0, null, new UniqueTroopDescriptor(1), "player");
                var independent = new CoopAgentOrigin(soldier, ally.Party, 0, null, new UniqueTroopDescriptor(2), "ally");
                var attached = new CoopAgentOrigin(soldier, member.Party, 0, null, new UniqueTroopDescriptor(3), "member");
                var origins = new[] { own, independent, attached };
                var supplier = new CoopTroopSupplier("M1", side, client.ObjectManager, budget);
                supplier.SetReserve(origins.Select(origin => new PartyReserve(origin.MapEventPartyId, 1,
                    new[] { new TroopReserveEntry(origin.UniqueSeed, "troop", 0) })).ToArray(),
                    sideTotal: 3, playerOwnedParties: 1, authoritativeBattleSize: 1000);
                foreach (var origin in origins)
                    QueueRecovery(fielder, supplier, side, origin.MapEventPartyId, new[] { origin });

                fielder.FieldRecoverySide(side, origins.Length, new Dictionary<Formation, bool>(), sideSpawnsHorses: false);

                var ownAgent = Assert.Single(mission.Agents, agent => agent.Origin == own);
                var armyAgent = Assert.Single(mission.Agents, agent => agent.Origin == attached);
                var allyAgent = Assert.Single(mission.Agents, agent => agent.Origin == independent);
                Assert.Same(playerTeam, ownAgent.Team);
                Assert.Same(playerTeam, armyAgent.Team);
                Assert.Same(allyTeam, allyAgent.Team);
                Assert.Same(allyTeam.GetFormation(soldier.GetFormationClass()), allyAgent.Formation);
                Assert.Same(playerTeam.GetFormation(soldier.GetFormationClass()), ownAgent.Formation);
                Assert.Same(ownAgent.Formation, armyAgent.Formation);
            }
            finally
            {
                Campaign.Current.MainParty = previousMainParty;
            }
        });
    }

    [Fact]
    public void TakeMigrationReserve_HandsOverTheSidesQueue_OnceAndWithoutLiveSeedsOrPartiesNoLongerInScope()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var casualties = new CasualtyAttributionMap();
            using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), casualties, new BattleAgentBudget());
            var character = (CharacterObject)Game.Current.PlayerTroop;
            // The reserve now holds only the pirates; the returned player's party left this host's scope.
            var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve("pirates", 3, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                sideTotal: 3, playerOwnedParties: 0, authoritativeBattleSize: 1000);
            QueueRecovery(fielder, supplier, BattleSideEnum.Defender, "pirates",
                Enumerable.Range(1, 3).Select(seed => new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(seed), "pirates")));
            QueueRecovery(fielder, supplier, BattleSideEnum.Defender, "returned",
                new[] { new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(7), "returned") });

            // Seed 2 already came back as a replayed agent.
            var replayed = Mission.Current.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
            var replayedId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("host", replayedId, replayed));
            casualties.Record(replayedId, "pirates", 2, "troop");

            var taken = fielder.TakeMigrationReserve(BattleSideEnum.Defender);

            Assert.Equal(new[] { 1, 3 }, taken.Select(origin => origin.UniqueSeed));
            Assert.Empty(fielder.TakeMigrationReserve(BattleSideEnum.Defender));
            Assert.Empty(fielder.TakeMigrationReserve(BattleSideEnum.Attacker));
            Assert.Empty(fielder.TakeMigrationReserve(BattleSideEnum.None));
        });
    }

    // M7: the naval queue rechecks taken troops with the same party and seed rule, so a replay after the take is caught.
    [Fact]
    public void RemoveLateReplayed_RemovesOnlyALiveAgentWithTheOriginsPartyAndSeed()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var casualties = new CasualtyAttributionMap();
            using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), casualties, new BattleAgentBudget());
            var character = (CharacterObject)Game.Current.PlayerTroop;
            var replayedOrigin = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(2), "pirates");
            var otherSeed = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(3), "pirates");
            var otherParty = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(2), "raiders");
            var waiting = new List<CoopAgentOrigin> { replayedOrigin };
            Assert.Equal(0, fielder.RemoveLateReplayed(waiting));

            var replayed = Mission.Current.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
            var replayedId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("host", replayedId, replayed));
            casualties.Record(replayedId, "pirates", 2, "troop");
            waiting = new List<CoopAgentOrigin> { replayedOrigin, otherSeed, otherParty };

            Assert.Equal(1, fielder.RemoveLateReplayed(waiting));
            Assert.Equal(new[] { otherSeed, otherParty }, waiting);
        });
    }

    private static ReinforcementFielder CreateFielder(EnvironmentInstance client, IAgentFormationAssigner formationAssigner,
        ICasualtyAttributionMap casualties, IBattleAgentBudget budget)
    {
        var registry = client.Resolve<INetworkAgentRegistry>();
        var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
        return new ReinforcementFielder(client.Resolve<Common.Messaging.IMessageBroker>(), client.ObjectManager,
            component, Mock.Of<IBattleSession>(), Mock.Of<IBattleDeploymentCoordinator>(),
            formationAssigner, casualties, budget, client.Resolve<IBattleTeamResolver>());
    }

    // The queue TryQueueMigrationReserves builds from the roster once both reserve replies arrived.
    private static void QueueRecovery(ReinforcementFielder fielder, CoopTroopSupplier supplier, BattleSideEnum side, string partyId,
        IEnumerable<CoopAgentOrigin> origins)
    {
        var recoveryType = typeof(ReinforcementFielder).GetNestedType("RecoveryParty", BindingFlags.NonPublic)!;
        var recovery = Activator.CreateInstance(recoveryType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            new object?[] { supplier, partyId, new Queue<CoopAgentOrigin>(origins) }, null);
        var queues = (IList[])AccessTools.Field(typeof(ReinforcementFielder), "recoveryParties").GetValue(fielder)!;
        queues[(int)side].Add(recovery);
        var partyIds = (HashSet<string>)AccessTools.Field(typeof(ReinforcementFielder), "recoveryPartyIds").GetValue(fielder)!;
        partyIds.Add(partyId);
    }
}
