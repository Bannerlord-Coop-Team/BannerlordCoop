using Autofac;
using Common.Logging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Moq;
using Serilog.Events;
using System.Collections;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// K5: a naval battle fields a promoted host's recovered reserve on its hulls, not the land spawn path, minus late replays and
/// parties outside this host's reserve scope; also the land tick's battle size limit. #2506: the team a recovered troop joins,
/// where it spawns when that team has no reinforcement plan, and what a recovery batch does to an ally formation's order.
/// </summary>
public class ReinforcementFielderMigrationReserveTests : MissionTestEnvironment
{
    private const string AllyPartyId = "ally";
    private static readonly Vec3 MainTeamFramePosition = new(30, 40, 5);
    private static readonly Vec2 MainTeamFrameDirection = new(1, 0);
    private static SpawnFrameRequest? spawnFrameRequest;

    public ReinforcementFielderMigrationReserveTests(ITestOutputHelper output) : base(output, numClients: 1) { }

    [Fact]
    public void RecoveredTroop_OnAnAllyTeamWithNoReinforcementPlan_SpawnsAtTheMainTeamsFrame()
    {
        FieldTroopOnTheAllyTeam(allyTeamPlanned: false, (mainTeam, allyTeam, agent, frameRequest) =>
        {
            Assert.Same(allyTeam, agent.Team);
            Assert.Equal(new SpawnFrameRequest(mainTeam, FormationClass.NumberOfAllFormations, true), frameRequest);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.Equal(MainTeamFramePosition, mirror.Position);
            Assert.Equal(MainTeamFrameDirection, mirror.MovementDirection);
        });
    }

    [Fact]
    public void RecoveredTroop_OnAPlannedAllyTeam_LeavesSpawnFrameToTheMission()
    {
        FieldTroopOnTheAllyTeam(allyTeamPlanned: true, (_, allyTeam, agent, frameRequest) =>
        {
            Assert.Same(allyTeam, agent.Team);
            Assert.Null(frameRequest);
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            // The mock spawn leaves an unset InitialPosition and InitialDirection at their defaults.
            Assert.Equal(default(Vec3), mirror.Position);
            Assert.Equal(default(Vec2), mirror.MovementDirection);
        });
    }

    [Theory]
    [InlineData(1, true, MovementOrder.MovementOrderEnum.Advance)]
    [InlineData(0, false, MovementOrder.MovementOrderEnum.Charge)]
    public void RecoveryTick_ChargesAnAllyFormationOnlyWhenItWasEmpty(int troopsAlreadyInFormation, bool aiControlledBefore,
        MovementOrder.MovementOrderEnum expectedOrder)
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var partyId = CreateRegisteredObject<MobileParty>();
        var client = Clients.First();
        SetControllerId(client, "host");
        var instanceId = "recovery-" + Guid.NewGuid();
        try
        {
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
                // An order the ally team's AI gave before the batch.
                allyFormation.Order = MovementOrder.MovementOrderEnum.Advance;
                allyFormation.IsAIControlled = aiControlledBefore;
                AddStubSpawnLogic(mission);
                // Attackers total 2 so their target leaves a slot beside the occupant; defenders own none of theirs.
                var attackers = new CoopTroopSupplier(instanceId, side, client.ObjectManager, new BattleAgentBudget());
                attackers.SetReserve(new[] { new PartyReserve(AllyPartyId, 0, new[] { new TroopReserveEntry(1, "troop", 0),
                    new TroopReserveEntry(2, "troop", 0) }) }, sideTotal: 2, playerOwnedParties: 0, authoritativeBattleSize: 1000);
                var defenders = new CoopTroopSupplier(instanceId, BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
                defenders.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
                CoopTroopSupplierRegistry.Register(attackers);
                CoopTroopSupplierRegistry.Register(defenders);
                var (controller, origin) = CreateControllerWithQueuedTroop(client, mainTeam, allyTeam, attackers, partyId, soldier);
                Assert.True(controller.Session.TryBegin(instanceId));
                client.Resolve<IBattleHostRegistry>().Set(instanceId, new BattleHostAssignment("host", Array.Empty<string>()));
                controller.Deployment.OnLocalDeploymentFinished();

                var errors = ErrorsLoggedBy(controller.Context.ReinforcementFielder.Tick);

                // Tick logs what it catches, so a throw after the troop joined would otherwise pass the occupied row.
                Assert.Empty(errors);
                Assert.Same(allyFormation.Shell, Assert.Single(mission.Agents, agent => agent.Origin == origin).Formation);
                Assert.Equal(expectedOrder, allyFormation.Order);
                Assert.True(allyFormation.Shell.IsAIControlled);
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(instanceId);
        }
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
    public void ReturningOwner_WithNoInitialWave_FieldsTheHostsPendingRecoveryAsSlotsOpen()
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var (battleId, partyIds, heroIds) = SetupCoopBattleWithHeroes("host", "returner");
        var troopId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        SetControllerId(client, "returner");
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        try
        {
            client.Call(() =>
            {
                const BattleSideEnum side = BattleSideEnum.Defender;
                var mission = fixture.CreateMission(client);
                mission.PlayerTeam = mission.DefenderTeam;
                var team = mission.DefenderTeam.Shell;
                var hero = client.GetRegisteredObject<Hero>(heroIds[1]);
                Game.Current.PlayerTroop = hero.CharacterObject;
                Assert.True(client.ObjectManager.TryGetId(hero.CharacterObject, out var heroId));
                var party = client.GetRegisteredObject<MobileParty>(partyIds[1]);
                var eventParty = party.MapEvent.DefenderSide.Parties.Single(value => value.Party == party.Party);
                Assert.True(client.ObjectManager.TryGetId(eventParty, out var partyId));
                var entries = Enumerable.Range(1, 5).Select(seed =>
                    new TroopReserveEntry(seed, seed == 1 ? heroId : troopId, 0)).ToArray();
                var budget = new BattleAgentBudget();
                var host = new CoopTroopSupplier(battleId, side, client.ObjectManager, budget);
                var reserve = new[] { new PartyReserve(partyId, 2, entries) };
                host.SetReserve(reserve, 5, 0, 6);
                var recovery = host.ClaimRecoveryTroops(partyId, new Dictionary<string, int> { [troopId] = 3 },
                    new HashSet<int> { 3, 4, 5 });
                var recovered = recovery.Dequeue();
                var survivor = mission.SpawnAgent(new AgentBuildData(recovered.Troop).Team(team).TroopOrigin(recovered));
                host.SetReserve(reserve, 5, 0, 6);
                Assert.Equal(3, Assert.Single(host.GetSuppliedByParty()).supplied);
                var flush = Assert.Single(host.SetReserve(Array.Empty<PartyReserve>(), 5, 1, 6));
                Assert.Equal(3, flush.Supplied);
                Assert.Empty(recovery);

                var defender = new CoopTroopSupplier(battleId, side, client.ObjectManager, budget);
                var attacker = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, budget);
                defender.SetReserve(new[] { new PartyReserve(partyId, flush.Supplied, entries, isReceiverPlayerParty: true) }, 5, 1, 6);
                attacker.SetReserve(Array.Empty<PartyReserve>(), 5, 1, 6);
                CoopTroopSupplierRegistry.Register(defender);
                CoopTroopSupplierRegistry.Register(attacker);
                var logic = HeadlessSpawnEngine.CreateSpawnLogic(mission.Shell);
                logic._spawnSettings = new MissionSpawnSettings(MissionSpawnSettings.InitialSpawnMethod.FreeAllocation,
                    MissionSpawnSettings.ReinforcementTimingMethod.GlobalTimer, MissionSpawnSettings.ReinforcementSpawnMethod.Wave,
                    globalReinforcementInterval: 3f, reinforcementWavePercentage: 0.5f);
                var context = new MissionBattleSideSpawnContext(logic, side, defender, isPlayerSide: true);
                logic._battleSideSpawnContexts[(int)side] = context;
                defender.SpawnContext = context;
                mission.Shell.MissionBehaviors.Add(logic);
                var phase = new MissionSpawnPhase { TotalSpawnNumber = 5, InitialSpawnNumber = 3 };
                logic._phases[(int)side].Add(phase);
                var broker = client.Resolve<Coop.Api.Messaging.IMessageBroker>();
                var handler = new CoopBattleMissionSpawnHandler(defender, attacker, broker, side) { _missionAgentSpawnLogic = logic };
                handler.ClampPhasesToOwnedShare(side, defender.CaptureAllocationSnapshot());
                Assert.Equal(0, phase.InitialSpawnNumber);
                Assert.Equal(2, phase.RemainingSpawnNumber);
                Assert.Equal(0, context.ComputeWaveBatch(phase));

                mission.SpawnAgent(new AgentBuildData(hero.CharacterObject).Team(team).Controller(AgentControllerType.Player));
                var registry = client.Resolve<INetworkAgentRegistry>();
                var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
                var session = Mock.Of<IBattleSession>(value => value.InstanceId == battleId && value.OwnControllerId == "returner");
                using var fielder = new ReinforcementFielder(broker, client.ObjectManager, component, session,
                    Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted), Mock.Of<IAgentFormationAssigner>(),
                    new CasualtyAttributionMap(), budget, TeamResolverReturning(team, team));
                Assert.Empty(ErrorsLoggedBy(fielder.Tick));
                Assert.Equal(3, mission.Agents.Count);
                Assert.Equal(4, Assert.Single(defender.GetSuppliedByParty()).supplied);
                Assert.True(AgentMirror.TryGet(survivor, out var removed));
                removed.IsActive = false;
                Assert.Empty(ErrorsLoggedBy(fielder.Tick));
                Assert.Equal(new[] { 3, 4, 5 }, mission.Agents.Select(agent => agent.Origin)
                    .OfType<CoopAgentOrigin>().Select(origin => origin.UniqueSeed).OrderBy(seed => seed));
                Assert.Equal(5, Assert.Single(defender.GetSuppliedByParty()).supplied);
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(battleId);
        }
    }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void Tick_LatePartyRecovery_FillsOnlyTheBattleSizeLeftByTheOtherSide(BattleSideEnum recoveringSide)
    {
        const int battleSize = 4;
        const int opponents = 3;
        using var fixture = new MissionEngineFixture();
        var (mapEventId, partyIds) = SetupCoopBattle("host", "peer");
        // Fresh test environments reuse map-event ids, so drop a reserve an earlier test buffered in the static registry.
        CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
            var session = Mock.Of<IBattleSession>(value => value.InstanceId == mapEventId
                && value.OwnControllerId == "host" && value.IsLocalHost);
            var budget = new BattleAgentBudget();
            using var fielder = new ReinforcementFielder(client.Resolve<Coop.Api.Messaging.IMessageBroker>(), client.ObjectManager,
                component, session, Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted),
                Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(), budget, client.Resolve<IBattleTeamResolver>());
            var character = (CharacterObject)Game.Current.PlayerTroop;
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyIds[0], out var party));
            var opposingTeam = recoveringSide == BattleSideEnum.Attacker ? mock.DefenderTeam.Shell : mock.AttackerTeam.Shell;
            for (int index = 0; index < opponents; index++)
                mock.SpawnAgent(new AgentBuildData(character).Team(opposingTeam));

            var recovering = new CoopTroopSupplier(mapEventId, recoveringSide, client.ObjectManager, budget);
            var opposing = new CoopTroopSupplier(mapEventId, opposingTeam.Side, client.ObjectManager, budget);
            var entries = Enumerable.Range(1, 3).Select(seed => new TroopReserveEntry(seed, "troop", 0)).ToArray();
            recovering.SetReserve(new[] { new PartyReserve("late", 0, entries) }, sideTotal: entries.Length, playerOwnedParties: 0,
                authoritativeBattleSize: battleSize);
            opposing.SetReserve(Array.Empty<PartyReserve>(), sideTotal: opponents, playerOwnedParties: 0,
                authoritativeBattleSize: battleSize);
            QueueRecovery(fielder, recovering, recoveringSide, "late", entries.Select(entry =>
                new CoopAgentOrigin(character, party.Party, 0, null, new UniqueTroopDescriptor(entry.Seed), "late")));

            var logic = Common.Util.ObjectHelper.SkipConstructor<DefaultBattleMissionAgentSpawnLogic>();
            logic._spawnSettings = MissionSpawnSettings.CreateDefaultSpawnSettings();
            AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_battleSideSpawnContexts").SetValue(logic,
                new[] { recovering, opposing }.OrderBy(supplier => supplier.Side).Select(supplier =>
                    new MissionBattleSideSpawnContext(logic, supplier.Side, supplier, supplier == recovering)).ToArray());
            mock.Shell.MissionBehaviors.Add(logic);
            CoopTroopSupplierRegistry.Register(recovering);
            CoopTroopSupplierRegistry.Register(opposing);
            try
            {
                fielder.Tick();

                Assert.Equal(battleSize, mock.Agents.Count);
                Assert.Equal(new[] { 2, 3 }, fielder.TakeMigrationReserve(recoveringSide).Select(origin => origin.UniqueSeed));
            }
            finally
            {
                CoopTroopSupplierRegistry.ClearBattle(mapEventId);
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

            Assert.True(fielder.HasMigrationReserve(BattleSideEnum.Defender));

            var taken = fielder.TakeMigrationReserve(BattleSideEnum.Defender);

            Assert.Equal(new[] { 1, 3 }, taken.Select(origin => origin.UniqueSeed));
            Assert.False(fielder.HasMigrationReserve(BattleSideEnum.Defender));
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
        ICasualtyAttributionMap casualties, IBattleAgentBudget budget, IBattleTeamResolver? teamResolver = null)
    {
        var registry = client.Resolve<INetworkAgentRegistry>();
        var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
        return new ReinforcementFielder(client.Resolve<Coop.Api.Messaging.IMessageBroker>(), client.ObjectManager,
            component, Mock.Of<IBattleSession>(), Mock.Of<IBattleDeploymentCoordinator>(),
            formationAssigner, casualties, budget, teamResolver ?? client.Resolve<IBattleTeamResolver>());
    }

    // A controller with one troop queued on its own fielder, for a test that ticks it through the controller's session
    // and deployment.
    private static (CoopBattleController Controller, CoopAgentOrigin Origin) CreateControllerWithQueuedTroop(
        EnvironmentInstance client, Team mainTeam, Team resolvedTeam, CoopTroopSupplier supplier, string partyId,
        CharacterObject troop)
    {
        var controller = client.Container.Resolve<CoopBattleController>(
            new TypedParameter(typeof(IBattleTeamResolver), TeamResolverReturning(mainTeam, resolvedTeam)));
        var origin = CreateAllyOrigin(client, partyId, troop);
        QueueRecovery((ReinforcementFielder)controller.Context.ReinforcementFielder, supplier, supplier.Side, AllyPartyId,
            new[] { origin });
        return (controller, origin);
    }

    private static IBattleTeamResolver TeamResolverReturning(Team mainTeam, Team resolvedTeam)
    {
        var teams = new Mock<IBattleTeamResolver>();
        teams.Setup(resolver => resolver.ResolveReinforcementTeam(mainTeam, It.IsAny<IAgentOriginBase>()))
            .Returns(resolvedTeam);
        return teams.Object;
    }

    private static CoopAgentOrigin CreateAllyOrigin(EnvironmentInstance client, string partyId, CharacterObject troop)
    {
        var party = client.GetRegisteredObject<MobileParty>(partyId);
        return new CoopAgentOrigin(troop, party.Party, 0, null, new UniqueTroopDescriptor(1), AllyPartyId);
    }

    // Fields one regular troop the resolver puts on the ally team, with the main team's reinforcement plan made, then
    // hands assertSpawn the main team, the ally team, the spawned agent and the spawn frame request (null if none).
    private void FieldTroopOnTheAllyTeam(bool allyTeamPlanned,
        Action<Team, Team, Agent, SpawnFrameRequest?> assertSpawn)
    {
        using var fixture = new MissionEngineFixture();
        NpcReleaseMockPatches.Apply();
        var partyId = CreateRegisteredObject<MobileParty>();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        var harmony = new Harmony("e2e.reinforcement-spawn-frame");
        spawnFrameRequest = null;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.GetFormationSpawnFrame)),
                prefix: new HarmonyMethod(typeof(ReinforcementFielderMigrationReserveTests), nameof(RecordSpawnFrame)));
            client.Call(() =>
            {
                const BattleSideEnum side = BattleSideEnum.Attacker;
                var mission = fixture.CreateMission(client);
                mission.PlayerTeam = mission.AttackerTeam;
                var mainTeam = mission.AddTeam(side);
                var allyTeam = mission.AddTeam(side);
                var plannedTeams = new List<Team> { mainTeam };
                if (allyTeamPlanned) plannedTeams.Add(allyTeam);
                SetReinforcementPlans(mission, plannedTeams.ToArray());
                var supplier = new CoopTroopSupplier("M1", side, client.ObjectManager, new BattleAgentBudget());
                supplier.SetReserve(new[] { new PartyReserve(AllyPartyId, 1, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                    sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
                using var fielder = CreateFielder(client, new AgentFormationAssigner(), new CasualtyAttributionMap(),
                    new BattleAgentBudget(), TeamResolverReturning(mainTeam, allyTeam));
                var origin = CreateAllyOrigin(client, partyId, client.GetRegisteredObject<CharacterObject>(troopId));
                QueueRecovery(fielder, supplier, side, AllyPartyId, new[] { origin });

                fielder.FieldRecoverySide(side, 1, new Dictionary<Formation, bool>(), sideSpawnsHorses: false);

                var spawned = Assert.Single(mission.Agents, agent => agent.Origin == origin);
                assertSpawn(mainTeam, allyTeam, spawned, spawnFrameRequest);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            spawnFrameRequest = null;
        }
    }

    /// <summary>The <c>GetFormationSpawnFrame</c> request the recorder captured.</summary>
    private sealed record SpawnFrameRequest(Team Team, FormationClass FormationClass, bool IsReinforcement);

    // The native frame reads the team's deployment plan from the scene, so record the frame request instead.
    private static bool RecordSpawnFrame(Team team, FormationClass formationClass, bool isReinforcement,
        ref WorldPosition spawnPosition, ref Vec2 spawnDirection)
    {
        spawnFrameRequest = new SpawnFrameRequest(team, formationClass, isReinforcement);
        spawnPosition = new WorldPosition(new UIntPtr(1), UIntPtr.Zero, MainTeamFramePosition, true);
        spawnDirection = MainTeamFrameDirection;
        return false;
    }

    // Only the given teams get a made reinforcement plan, as the spawn path makes one only for a team it fields troops for.
    private static void SetReinforcementPlans(MockMission mission, params Team[] plannedTeams)
    {
        var plan = new DefaultMissionDeploymentPlan(mission.Shell);
        foreach (var team in plannedTeams)
        {
            var teamPlan = ObjectHelper.SkipConstructor<DefaultTeamDeploymentPlan>();
            teamPlan._currentReinforcementPlan = ObjectHelper.SkipConstructor<DefaultDeploymentPlan>();
            teamPlan._currentReinforcementPlan.IsPlanMade = true;
            plan._teamDeploymentPlans.Add((team, teamPlan));
        }
        mission.Shell._deploymentPlan = plan;
    }

    // The errors logged on this thread while action runs; other environments' timers log on their own threads.
    private static List<string> ErrorsLoggedBy(Action action)
    {
        var errors = new List<string>();
        int thread = System.Environment.CurrentManagedThreadId;
        Action<string> record = message =>
        {
            if (System.Environment.CurrentManagedThreadId == thread) errors.Add(message);
        };
        OutputSinkManager.AddLogCallback(record, LogEventLevel.Error);
        try
        {
            action();
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(record);
        }
        return errors;
    }

    // FieldMigrationReserves reads only the spawn settings and side contexts; the constructor needs the native agent API.
    private static void AddStubSpawnLogic(MockMission mission)
    {
        var spawnLogic = ObjectHelper.SkipConstructor<DefaultBattleMissionAgentSpawnLogic>();
        spawnLogic._spawnSettings = MissionSpawnSettings.CreateDefaultSpawnSettings();
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic),
            nameof(DefaultBattleMissionAgentSpawnLogic._battleSideSpawnContexts)).SetValue(spawnLogic,
            new[] { ObjectHelper.SkipConstructor<MissionBattleSideSpawnContext>(),
                ObjectHelper.SkipConstructor<MissionBattleSideSpawnContext>() });
        mission.Shell.MissionBehaviors.Add(spawnLogic);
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
