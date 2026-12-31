using Autofac;
using Common.Logging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Data;
using Missions.Messages;
using Moq;
using Serilog.Events;
using System.Collections;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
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
    private const int BattleSize = 4;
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
            var instanceId = "recovery-" + Guid.NewGuid();
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = player;
            try
            {
                var budget = new BattleAgentBudget();
                using var fielder = CreateFielder(client, new AgentFormationAssigner(), new CasualtyAttributionMap(), budget,
                    session: Mock.Of<IBattleSession>(value => value.InstanceId == instanceId));
                var soldier = (CharacterObject)Game.Current.PlayerTroop;
                var own = new CoopAgentOrigin(soldier, player.Party, 0, null, new UniqueTroopDescriptor(1), "player");
                var independent = new CoopAgentOrigin(soldier, ally.Party, 0, null, new UniqueTroopDescriptor(2), "ally");
                var attached = new CoopAgentOrigin(soldier, member.Party, 0, null, new UniqueTroopDescriptor(3), "member");
                var origins = new[] { own, independent, attached };
                var supplier = new CoopTroopSupplier(instanceId, side, client.ObjectManager, budget);
                supplier.SetReserve(origins.Select(origin => new PartyReserve(origin.MapEventPartyId, 1,
                    new[] { new TroopReserveEntry(origin.UniqueSeed, "troop", 0) })).ToArray(),
                    sideTotal: 3, playerOwnedParties: 1, authoritativeBattleSize: 1000);
                CoopTroopSupplierRegistry.Register(supplier);
                foreach (var origin in origins)
                    QueueRecovery(supplier, origin);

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
                CoopTroopSupplierRegistry.ClearBattle(instanceId);
                Campaign.Current.MainParty = previousMainParty;
            }
        });
    }

    [Fact]
    public void FieldRecoverySide_FollowsTheNextPartyOrUsesItsSlotWhenItLeaves()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var instanceId = "recovery-" + Guid.NewGuid();
        try
        {
            client.Call(() =>
            {
                const BattleSideEnum side = BattleSideEnum.Defender;
                var mission = fixture.CreateMission(client);
                var team = mission.DefenderTeam.Shell;
                var budget = new BattleAgentBudget();
                using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(),
                    budget, TeamResolverReturning(team, team), Mock.Of<IBattleSession>(value => value.InstanceId == instanceId));
                var supplier = new CoopTroopSupplier(instanceId, side, client.ObjectManager, budget);
                CoopTroopSupplierRegistry.Register(supplier);
                PartyReserve Reserve(string id, int seed) => new(id, 0, new[]
                {
                    new TroopReserveEntry(seed, troopId, 0), new TroopReserveEntry(seed + 1, troopId, 0),
                });
                var first = Reserve("first", 1);
                var second = Reserve("second", 3);
                var third = Reserve("third", 5);
                var parties = new[] { first, second, third };
                supplier.SetReserve(parties, 6, 0, BattleSize);
                foreach (var party in parties)
                    supplier.ClaimRecoveryTroops(party.PartyId, new Dictionary<string, int>(), _ => false, new HashSet<int>());

                void FieldOne() => Assert.Equal(1, fielder.FieldRecoverySide(side, 1, new Dictionary<Formation, bool>(),
                    sideSpawnsHorses: false));

                FieldOne();
                // The second party left. The third now occupies its slot.
                supplier.SetReserve(new[] { first, third }, 6, 1, BattleSize);
                FieldOne();
                // The first party is next even though the refresh moved it to the end.
                supplier.SetReserve(new[] { third, first }, 6, 1, BattleSize);
                FieldOne();
                FieldOne();

                Assert.Equal(new[] { "first", "third", "first", "third" },
                    mission.Agents.OrderBy(agent => agent.Index)
                        .Select(agent => Assert.IsType<CoopAgentOrigin>(agent.Origin).MapEventPartyId));
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(instanceId);
        }
    }

    [Fact]
    public void FieldRecoverySide_FailedSpawn_LosesOnlyThatTroop()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var instanceId = "recovery-" + Guid.NewGuid();
        try
        {
            client.Call(() =>
            {
                const BattleSideEnum side = BattleSideEnum.Defender;
                var mission = fixture.CreateMission(client);
                var team = mission.DefenderTeam.Shell;
                var teams = new Mock<IBattleTeamResolver>();
                teams.SetupSequence(resolver => resolver.ResolveReinforcementTeam(team, It.IsAny<IAgentOriginBase>()))
                    .Throws(new InvalidOperationException("First spawn failed"))
                    .Returns(team);
                var budget = new BattleAgentBudget();
                using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(),
                    budget, teams.Object, Mock.Of<IBattleSession>(value => value.InstanceId == instanceId));
                var supplier = new CoopTroopSupplier(instanceId, side, client.ObjectManager, budget);
                CoopTroopSupplierRegistry.Register(supplier);
                var parties = new[]
                {
                    new PartyReserve("first", 0, new[]
                    {
                        new TroopReserveEntry(1, troopId, 0), new TroopReserveEntry(2, troopId, 0),
                    }),
                    new PartyReserve("second", 0, new[] { new TroopReserveEntry(3, troopId, 0) }),
                };
                supplier.SetReserve(parties, 3, 0, BattleSize);
                foreach (var party in parties)
                    supplier.ClaimRecoveryTroops(party.PartyId, new Dictionary<string, int>(), _ => false, new HashSet<int>());

                int Field(int slots) => fielder.FieldRecoverySide(side, slots, new Dictionary<Formation, bool>(),
                    sideSpawnsHorses: false);

                Assert.Equal(0, Field(2));
                Assert.Equal(new[] { 2, 3 }, supplier.GetPendingRecovery().Select(origin => origin.UniqueSeed));

                Assert.Equal(1, Field(1));
                var spawned = Assert.IsType<CoopAgentOrigin>(Assert.Single(mission.Agents).Origin);
                Assert.Equal("second", spawned.MapEventPartyId);
                Assert.Equal(2, Assert.Single(supplier.GetPendingRecovery()).UniqueSeed);
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(instanceId);
        }
    }

    [Fact]
    public void ReturningOwner_WithNoInitialWave_FieldsTheHostsPendingRecoveryAsSlotsOpen()
    {
        WithReturningOwner(scenario =>
        {
            // Local commit and an ally's join info can both precede the holder's last batch.
            scenario.Fielder.OnAgentReplayReceived("ally");
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(2, scenario.Mission.Agents.Count);
            Assert.Equal(0, scenario.Fielder.RecoveryReserveCount(scenario.Defender.Side));

            scenario.Fielder.OnAgentReplayReceived("host");
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(0, scenario.Phase.RemainingSpawnNumber);
            Assert.Equal(3, scenario.Mission.Agents.Count);
            Assert.Equal(4, Assert.Single(scenario.Defender.GetCommittedSupplyByParty()).committed);
            Assert.True(AgentMirror.TryGet(scenario.Survivor, out var removed));
            removed.IsActive = false;
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(new[] { 1, 3, 4, 5 }, scenario.Mission.Agents.Select(agent => agent.Origin)
                .OfType<CoopAgentOrigin>().Select(origin => origin.UniqueSeed).OrderBy(seed => seed));
            Assert.Equal(5, Assert.Single(scenario.Defender.GetCommittedSupplyByParty()).committed);
        });
    }

    [Fact]
    public void ReturningOwner_WithNoInitialPlan_QueuesReservesWithoutAnnouncingALatePlan()
    {
        var harmony = new Harmony("e2e.late-deployment-plan");
        try
        {
            WithReturningOwner(scenario =>
            {
                harmony.Patch(AccessTools.Method(typeof(DefaultTeamDeploymentPlan), nameof(DefaultTeamDeploymentPlan.MakeDeploymentPlan)),
                    prefix: new HarmonyMethod(typeof(ReinforcementFielderMigrationReserveTests), nameof(MarkPlanMade)));
                var shell = scenario.Mission.Shell;
                AccessTools.Field(typeof(Mission), nameof(Mission._battleSpawnPathSelector))
                    .SetValue(shell, ObjectHelper.SkipConstructor<BattleSpawnPathSelector>());
                var team = scenario.Mission.DefenderTeam.Shell;
                var plan = new DefaultMissionDeploymentPlan(shell)
                {
                    _formationSceneSpawnEntries = new FormationSceneSpawnEntry[2, (int)FormationClass.NumberOfAllFormations]
                };
                plan._teamDeploymentPlans.Add((team, new DefaultTeamDeploymentPlan(shell, team)));
                shell.GetMissionBehavior<DefaultBattleMissionAgentSpawnLogic>()._deploymentPlan = plan;
                // The deployment views are gone by the time the returning owner needs a plan.
                var listener = new Mock<IMissionListener>();
                listener.Setup(l => l.OnDeploymentPlanMade(It.IsAny<Team>(), It.IsAny<bool>())).Throws<NullReferenceException>();
                shell._listeners = new List<IMissionListener> { listener.Object };

                scenario.Fielder.OnAgentReplayReceived("host");
                Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));

                Assert.True(plan.IsReinforcementPlanMade(team));
                Assert.Equal(0, scenario.Phase.RemainingSpawnNumber);
                Assert.Equal(3, scenario.Mission.Agents.Count);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    // The real plan reads the scene, so only mark it as made.
    private static bool MarkPlanMade(DefaultTeamDeploymentPlan __instance, bool isReinforcement)
    {
        (isReinforcement ? __instance._currentReinforcementPlan : __instance._initialPlan).IsPlanMade = true;
        return false;
    }

    [Fact]
    public void BufferedReplay_HoldsASlotUntilItsDeathArrives()
    {
        WithReturningOwner(scenario =>
        {
            scenario.Pending.Add((scenario.Replay, false));
            scenario.Fielder.OnAgentReplayReceived("host");
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(2, scenario.Mission.Agents.Count);
            Assert.Equal(2, scenario.Fielder.RecoveryReserveCount(scenario.Defender.Side));
            Assert.Equal(3, Assert.Single(scenario.Defender.GetCommittedSupplyByParty()).committed);

            scenario.Pending[0] = (scenario.Replay, true);
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(3, scenario.Mission.Agents.Count);
            Assert.Equal(4, Assert.Single(scenario.Defender.GetCommittedSupplyByParty()).committed);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturningLeader_FieldsALateArmyPartyOnce_EvenWhenPromotedBeforeTheNextTick(bool promoted)
    {
        WithReturningOwner(scenario =>
        {
            scenario.Fielder.OnAgentReplayReceived("host");
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(0, scenario.Phase.RemainingSpawnNumber);

            var handler = scenario.Mission.Shell.GetMissionBehavior<CoopBattleMissionSpawnHandler>();
            handler._missionAgentSpawnLogic._phases[(int)BattleSideEnum.Attacker].Add(new MissionSpawnPhase());
            var lateParty = new PartyReserve(AllyPartyId, 0, new[] { new TroopReserveEntry(6, scenario.Replay.CharacterId, 0) },
                sideOffset: 10, playerOwnedPartiesBefore: 2);
            void Refresh(long revision)
            {
                scenario.Defender.SetReserve(new[] { scenario.OwnParty, lateParty }, 11, 2, 12, revision);
                scenario.Attacker.SetReserve(Array.Empty<PartyReserve>(), 10, 1, 12, revision);
                handler.ReconcileRefreshedAllocation();
            }

            Refresh(1);
            if (promoted)
            {
                // The late party is already known when migration snapshots the leader's reserves.
                Mock.Get(scenario.Session).SetupGet(value => value.IsLocalHost).Returns(true);
                Mock.Get(scenario.Session).SetupGet(value => value.HostControllerId).Returns("returner");
                scenario.Fielder.PrepareForReserveOwnershipExpansion();
                Refresh(2);
            }

            Assert.Equal(1, scenario.Phase.RemainingSpawnNumber);
            foreach (var agent in scenario.Mission.Agents.Where(agent => agent.Origin.UniqueSeed != 1))
            {
                Assert.True(AgentMirror.TryGet(agent, out var removed));
                removed.IsActive = false;
            }
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Empty(ErrorsLoggedBy(scenario.Fielder.Tick));
            Assert.Equal(0, scenario.Phase.RemainingSpawnNumber);
            Assert.Equal(new[] { 1, 3, 4, 5, 6 },
                scenario.Mission.Agents.Select(agent => agent.Origin.UniqueSeed).OrderBy(seed => seed));
        });
    }

    /// <summary>A returning owner waiting for the host's last replay and room in the initial wave.</summary>
    private sealed record ReturningOwnerScenario(MockMission Mission, ReinforcementFielder Fielder,
        CoopTroopSupplier Defender, Agent Survivor, List<(BattleAgentSpawnData Spawn, bool Dead)> Pending,
        BattleAgentSpawnData Replay, MissionSpawnPhase Phase, IBattleSession Session, PartyReserve OwnParty,
        CoopTroopSupplier Attacker);

    private void WithReturningOwner(Action<ReturningOwnerScenario> verify)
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
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                var recovered = new CoopAgentOrigin(troop, party.Party, 0, null, new UniqueTroopDescriptor(3), partyId);
                var survivor = mission.SpawnAgent(new AgentBuildData(troop).Team(team).TroopOrigin(recovered));

                var defender = new CoopTroopSupplier(battleId, side, client.ObjectManager, budget);
                var attacker = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, budget);
                // Each player owns three of the six defender slots. The ally is still placing their troops.
                var ownParty = new PartyReserve(partyId, suppliedCount: 3, entries: entries,
                    isReceiverPlayerParty: true, playerOwnedRank: 0);
                defender.SetReserve(new[] { ownParty }, sideTotal: 10, playerOwnedParties: 2, authoritativeBattleSize: 12);
                attacker.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 10, playerOwnedParties: 1, authoritativeBattleSize: 12);
                CoopTroopSupplierRegistry.Register(defender);
                CoopTroopSupplierRegistry.Register(attacker);
                var logic = HeadlessSpawnEngine.CreateSpawnLogic(mission.Shell);
                logic._spawnSettings = new MissionSpawnSettings(MissionSpawnSettings.InitialSpawnMethod.FreeAllocation,
                    MissionSpawnSettings.ReinforcementTimingMethod.GlobalTimer, MissionSpawnSettings.ReinforcementSpawnMethod.Wave,
                    globalReinforcementInterval: 3f, reinforcementWavePercentage: 0.5f);
                var context = new MissionBattleSideSpawnContext(logic, side, defender, isPlayerSide: true);
                logic._battleSideSpawnContexts[(int)side] = context;
                defender.NativeReservations = new NativeTroopReservations(context);
                mission.Shell.MissionBehaviors.Add(logic);
                var phase = new MissionSpawnPhase { TotalSpawnNumber = 10, InitialSpawnNumber = 6 };
                logic._phases[(int)side].Add(phase);
                var broker = client.Resolve<Coop.Api.Messaging.IMessageBroker>();
                var handler = new CoopBattleMissionSpawnHandler(defender, attacker, broker, side) { _missionAgentSpawnLogic = logic };
                mission.Shell.MissionBehaviors.Add(handler);
                handler.ClampPhasesToOwnedShare(side, defender.CaptureAllocationSnapshot());
                Assert.Equal(0, phase.InitialSpawnNumber);
                Assert.Equal(2, phase.RemainingSpawnNumber);
                Assert.Equal(0, context.ComputeWaveBatch(phase));

                var heroOrigin = new CoopAgentOrigin(hero.CharacterObject, party.Party, 0, null, new UniqueTroopDescriptor(1), partyId);
                var player = mission.SpawnAgent(new AgentBuildData(hero.CharacterObject).Team(team)
                    .Controller(AgentControllerType.Player).TroopOrigin(heroOrigin));
                var registry = client.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryRegisterAgent("returner", Guid.NewGuid(), player));
                Assert.True(registry.TryRegisterAgent("host", Guid.NewGuid(), survivor));
                var session = Mock.Of<IBattleSession>(value => value.InstanceId == battleId
                    && value.OwnControllerId == "returner" && value.HostControllerId == "host");
                var pending = new List<(BattleAgentSpawnData Spawn, bool Dead)>();
                using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(),
                    budget, TeamResolverReturning(team, team), session, Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted),
                    () => pending);
                var replay = new BattleAgentSpawnData(Guid.NewGuid(), troopId, default, side, 100f, "host", partyId, 2,
                    new Equipment(), new BodyProperties(), new MissionEquipmentData(new()));
                verify(new ReturningOwnerScenario(mission, fielder, defender, survivor, pending, replay, phase,
                    session, ownParty, attacker));
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(battleId);
        }
    }

    [Fact]
    public void Tick_OwnershipSnapshotWaitsForQueuedInitialGrants_RecoversOnlyTheNewParty()
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, partyIds) = SetupCoopBattle("host", "peer");
        var troopId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        var budget = new BattleAgentBudget();
        var attacker = new CoopTroopSupplier(mapEventId, BattleSideEnum.Attacker, client.ObjectManager, budget);
        var defender = new CoopTroopSupplier(mapEventId, BattleSideEnum.Defender, client.ObjectManager, budget);
        using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(), budget,
            session: Mock.Of<IBattleSession>(value => value.InstanceId == mapEventId && value.IsLocalHost),
            deployment: Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted));
        CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        try
        {
            CoopTroopSupplierRegistry.Register(attacker);
            CoopTroopSupplierRegistry.Register(defender);
            var parties = new PartyReserve[2];
            client.Call(() =>
            {
                fixture.CreateMission(client);
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                for (int i = 0; i < parties.Length; i++)
                {
                    var party = client.GetRegisteredObject<MobileParty>(partyIds[i]);
                    var eventParty = party.Party.MapEventSide.Parties.Single(value => value.Party == party.Party);
                    Assert.True(client.ObjectManager.TryGetId(eventParty, out var partyId));
                    eventParty._roster = new FlattenedTroopRoster();
                    int seed = eventParty.Troops.Add(troop).UniqueSeed;
                    parties[i] = new PartyReserve(partyId, 0, new[] { new TroopReserveEntry(seed, troopId, 0) });
                }
            });

            void Grant(int revision, PartyReserve[] defenders)
            {
                client.SimulateMessage(Server.NetPeer, new NetworkBattleTroopReserve(mapEventId, (int)attacker.Side,
                    new[] { parties[0] }, 1, 1, revision, BattleSize), markGameThread: false);
                client.SimulateMessage(Server.NetPeer, new NetworkBattleTroopReserve(mapEventId, (int)defender.Side,
                    defenders, 1, 0, revision, BattleSize), markGameThread: false);
            }

            Grant(1, Array.Empty<PartyReserve>());
            client.SimulateMessage(Server.NetPeer, new NetworkBattleReserveOwnershipExpanded(mapEventId), markGameThread: false);
            Grant(2, new[] { parties[1] });
            Assert.False(attacker.IsPopulated);
            client.PumpGameThread();
            client.Call(() => Assert.Empty(ErrorsLoggedBy(fielder.Tick)));

            Assert.Empty(attacker.GetRecoveryPartyIds());
            Assert.Equal(parties[1].PartyId, Assert.Single(defender.GetRecoveryPartyIds()));
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Tick_RebuiltPartyRoster_QueuesOnlyTheWaitingReserveSeedsOnce(bool sawRout)
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, partyIds) = SetupCoopBattle("host", "peer");
        var troopId = CreateRegisteredObject<CharacterObject>();
        var routedId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        try
        {
            client.Call(() =>
            {
                const BattleSideEnum side = BattleSideEnum.Defender;
                var mission = fixture.CreateMission(client);
                AddStubSpawnLogic(mission);
                var party = client.GetRegisteredObject<MobileParty>(partyIds[1]);
                var eventParty = party.Party.MapEventSide.Parties.Single(value => value.Party == party.Party);
                Assert.True(client.ObjectManager.TryGetId(eventParty, out var partyId));
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                var routed = client.GetRegisteredObject<CharacterObject>(routedId);
                eventParty._roster = new FlattenedTroopRoster();
                var entries = Enumerable.Range(0, 7).Select(i => i == 3
                    ? new TroopReserveEntry(eventParty.Troops.Add(routed).UniqueSeed, routedId, 0)
                    : new TroopReserveEntry(eventParty.Troops.Add(troop).UniqueSeed, troopId, 0)).ToArray();

                // The late joiner's mission setup rebuilds the roster after the server saved the reserve.
                eventParty._roster = new FlattenedTroopRoster();
                eventParty.Troops.OnTroopKilled(eventParty.Troops.Add(troop));
                eventParty.Troops.OnTroopWounded(eventParty.Troops.Add(troop));
                eventParty.Troops.Add(troop, 4);
                eventParty.Troops.Add(routed);
                Assert.Empty(eventParty.Troops.Select(t => t.Descriptor.UniqueSeed).Intersect(entries.Select(e => e.Seed)));

                var registry = client.Resolve<INetworkAgentRegistry>();
                var casualties = new CasualtyAttributionMap();
                mission.SpawnAgent(new AgentBuildData(troop).Team(mission.AttackerTeam.Shell));
                var live = mission.SpawnAgent(new AgentBuildData(troop).Team(mission.DefenderTeam.Shell));
                var liveId = Guid.NewGuid();
                Assert.True(registry.TryRegisterAgent("host", liveId, live));
                casualties.Record(liveId, partyId, entries[2].Seed, troopId);
                // A successor joining after the rout gets no replay of it.
                if (sawRout)
                {
                    var routedAgentId = Guid.NewGuid();
                    casualties.Record(routedAgentId, partyId, entries[3].Seed, routedId);
                    casualties.RecordRemoval(routedAgentId);
                }

                var budget = new BattleAgentBudget();
                var defender = new CoopTroopSupplier(mapEventId, side, client.ObjectManager, budget);
                var attacker = new CoopTroopSupplier(mapEventId, BattleSideEnum.Attacker, client.ObjectManager, budget);
                CoopTroopSupplierRegistry.Register(defender);
                CoopTroopSupplierRegistry.Register(attacker);
                using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), casualties, budget,
                    session: Mock.Of<IBattleSession>(value => value.InstanceId == mapEventId && value.IsLocalHost),
                    deployment: Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted));

                fielder.PrepareForReserveOwnershipExpansion();
                // The supply report can still lag a rout witnessed locally.
                var reserve = new[] { new PartyReserve(partyId, sawRout ? 3 : 4, entries) };
                defender.SetReserve(reserve, sideTotal: entries.Length, playerOwnedParties: 0, authoritativeBattleSize: 2);
                attacker.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 2);
                Assert.Empty(ErrorsLoggedBy(fielder.Tick));
                defender.SetReserve(reserve, sideTotal: entries.Length, playerOwnedParties: 0, authoritativeBattleSize: 2);
                attacker.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 2);
                Assert.Empty(ErrorsLoggedBy(fielder.Tick));

                Assert.Equal(2, mission.Agents.Count);
                Assert.Equal(4, Assert.Single(defender.GetCommittedSupplyByParty()).committed);
                Assert.Empty(defender.SupplyTroops(1));
                var waiting = fielder.GetRecoveryReserve(side);
                Assert.Equal(entries.Skip(4).Select(entry => entry.Seed), waiting.Select(origin => origin.UniqueSeed));
                Assert.Equal(4, Assert.Single(defender.GetCommittedSupplyByParty()).committed);
                foreach (var origin in waiting) fielder.CompleteRecovery(origin);
                Assert.Empty(fielder.GetRecoveryReserve(side));
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        }
    }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void Tick_LatePartyRecovery_FillsOnlyTheBattleSizeLeftByTheOtherSide(BattleSideEnum recoveringSide)
    {
        WithLatePartyRecovery(recoveringSide, (mission, _, _, _, _) =>
        {
            Assert.Equal(BattleSize, mission.Agents.Count);
        });
    }

    [Fact]
    public void Tick_PartyReturnsAndDisconnectsAgainWhileTheBattleIsFull_RequeuesItsWaitingTroops()
    {
        const BattleSideEnum recoveringSide = BattleSideEnum.Defender;
        WithLatePartyRecovery(recoveringSide, (mission, fielder, recovering, entries, disconnect) =>
        {
            var flush = Assert.Single(recovering.SetReserve(Array.Empty<PartyReserve>(), sideTotal: entries.Length,
                playerOwnedParties: 1, authoritativeBattleSize: BattleSize));
            Assert.Equal(1, flush.Committed);
            Assert.Equal(0, fielder.RecoveryReserveCount(recoveringSide));

            disconnect(flush.Committed);
            Assert.Equal(BattleSize, mission.Agents.Count);
            Assert.Equal(entries.Skip(1).Select(entry => entry.Seed),
                fielder.GetRecoveryReserve(recoveringSide).Select(origin => origin.UniqueSeed));
        });
    }

    private void WithLatePartyRecovery(BattleSideEnum recoveringSide,
        Action<MockMission, ReinforcementFielder, CoopTroopSupplier, TroopReserveEntry[], Action<int>> verify)
    {
        const int opponents = 3;
        using var fixture = new MissionEngineFixture();
        var (mapEventId, partyIds) = SetupCoopBattle("host", "peer");
        var troopId = CreateRegisteredObject<CharacterObject>();
        // Fresh test environments reuse map-event ids, so drop a reserve an earlier test buffered in the static registry.
        CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var session = Mock.Of<IBattleSession>(value => value.InstanceId == mapEventId
                && value.OwnControllerId == "host" && value.IsLocalHost);
            var budget = new BattleAgentBudget();
            var casualties = new CasualtyAttributionMap();
            using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), casualties, budget,
                session: session, deployment: Mock.Of<IBattleDeploymentCoordinator>(value => value.IsCommitted));
            var character = client.GetRegisteredObject<CharacterObject>(troopId);
            var party = client.GetRegisteredObject<MobileParty>(partyIds[recoveringSide == BattleSideEnum.Attacker ? 0 : 1]);
            var eventParty = party.Party.MapEventSide.Parties.Single(value => value.Party == party.Party);
            Assert.True(client.ObjectManager.TryGetId(eventParty, out var partyId));
            eventParty._roster = new FlattenedTroopRoster();
            var entries = Enumerable.Range(1, 3).Select(_ =>
                new TroopReserveEntry(eventParty.Troops.Add(character).UniqueSeed, troopId, 0)).ToArray();
            var opposingTeam = recoveringSide == BattleSideEnum.Attacker ? mock.DefenderTeam.Shell : mock.AttackerTeam.Shell;
            for (int index = 0; index < opponents; index++)
                mock.SpawnAgent(new AgentBuildData(character).Team(opposingTeam));

            var recovering = new CoopTroopSupplier(mapEventId, recoveringSide, client.ObjectManager, budget);
            var opposing = new CoopTroopSupplier(mapEventId, opposingTeam.Side, client.ObjectManager, budget);
            void Disconnect(int supplied)
            {
                fielder.PrepareForReserveOwnershipExpansion();
                recovering.SetReserve(new[] { new PartyReserve(partyId, supplied, entries) }, sideTotal: entries.Length,
                    playerOwnedParties: 0, authoritativeBattleSize: BattleSize);
                opposing.SetReserve(Array.Empty<PartyReserve>(), sideTotal: opponents, playerOwnedParties: 0, authoritativeBattleSize: BattleSize);
                Assert.Empty(ErrorsLoggedBy(fielder.Tick));
            }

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
                Disconnect(0);
                var first = Assert.Single(mock.Agents, agent => agent.Origin is CoopAgentOrigin);
                var agentId = Guid.NewGuid();
                Assert.True(registry.TryRegisterAgent("host", agentId, first));
                casualties.Record(agentId, partyId, entries[0].Seed, troopId);

                verify(mock, fielder, recovering, entries, Disconnect);
            }
            finally
            {
                CoopTroopSupplierRegistry.ClearBattle(mapEventId);
            }
        });
    }

    [Fact]
    public void GetRecoveryReserve_CommitsOnlyAcceptedCrewAndLateReplaysAndDropsReturnedParties()
    {
        using var fixture = new MissionEngineFixture();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var casualties = new CasualtyAttributionMap();
            var instanceId = "recovery-" + Guid.NewGuid();
            using var fielder = CreateFielder(client, Mock.Of<IAgentFormationAssigner>(), casualties, new BattleAgentBudget(),
                session: Mock.Of<IBattleSession>(value => value.InstanceId == instanceId));
            var character = client.GetRegisteredObject<CharacterObject>(troopId);
            var supplier = new CoopTroopSupplier(instanceId, BattleSideEnum.Defender, client.ObjectManager, new BattleAgentBudget());
            var pirates = new PartyReserve("pirates", 0, Enumerable.Range(1, 3)
                .Select(seed => new TroopReserveEntry(seed, troopId, 0)).ToArray());
            var returned = new PartyReserve("returned", 0, new[] { new TroopReserveEntry(7, troopId, 0) });
            var reserve = new[] { pirates, returned };
            supplier.SetReserve(reserve, sideTotal: 4, playerOwnedParties: 0, authoritativeBattleSize: 1000);
            foreach (var party in reserve)
                supplier.ClaimRecoveryTroops(party.PartyId, new Dictionary<string, int>(), _ => false, new HashSet<int>());
            supplier.SetReserve(new[] { pirates }, sideTotal: 4, playerOwnedParties: 1, authoritativeBattleSize: 1000);

            // Seed 2 already came back as a replayed agent.
            var replayed = Mission.Current.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
            var replayedId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("host", replayedId, replayed));
            casualties.Record(replayedId, "pirates", 2, troopId);

            CoopTroopSupplierRegistry.Register(supplier);
            try
            {
                Assert.Equal(3, fielder.RecoveryReserveCount(BattleSideEnum.Defender));

                var taken = fielder.GetRecoveryReserve(BattleSideEnum.Defender);

                Assert.Equal(new[] { 1, 3 }, taken.Select(origin => origin.UniqueSeed));
                Assert.Equal(0, Assert.Single(supplier.GetCommittedSupplyByParty()).committed);
                fielder.CompleteRecovery(taken[0]);
                Assert.Equal(2, Assert.Single(supplier.GetCommittedSupplyByParty()).committed);
                Assert.Same(taken[1], Assert.Single(fielder.GetRecoveryReserve(BattleSideEnum.Defender)));
                fielder.CompleteRecovery(taken[1]);
                Assert.Equal(3, Assert.Single(supplier.GetCommittedSupplyByParty()).committed);
                Assert.Equal(0, fielder.RecoveryReserveCount(BattleSideEnum.Defender));
                Assert.Empty(fielder.GetRecoveryReserve(BattleSideEnum.Defender));
                Assert.Empty(fielder.GetRecoveryReserve(BattleSideEnum.Attacker));
                Assert.Empty(fielder.GetRecoveryReserve(BattleSideEnum.None));
            }
            finally
            {
                CoopTroopSupplierRegistry.ClearBattle(instanceId);
            }
        });
    }

    private static ReinforcementFielder CreateFielder(EnvironmentInstance client, IAgentFormationAssigner formationAssigner,
        ICasualtyAttributionMap casualties, IBattleAgentBudget budget, IBattleTeamResolver? teamResolver = null,
        IBattleSession? session = null, IBattleDeploymentCoordinator? deployment = null,
        Func<IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)>>? pendingPuppets = null)
    {
        var registry = client.Resolve<INetworkAgentRegistry>();
        var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
        return new ReinforcementFielder(client.Resolve<Coop.Api.Messaging.IMessageBroker>(), client.ObjectManager,
            component, session ?? Mock.Of<IBattleSession>(), deployment ?? Mock.Of<IBattleDeploymentCoordinator>(),
            formationAssigner, casualties, budget, teamResolver ?? client.Resolve<IBattleTeamResolver>(),
            pendingPuppets ?? (() => Array.Empty<(BattleAgentSpawnData, bool)>()));
    }

    // The controller ticks recovery through its own session and deployment.
    private static (CoopBattleController Controller, CoopAgentOrigin Origin) CreateControllerWithQueuedTroop(
        EnvironmentInstance client, Team mainTeam, Team resolvedTeam, CoopTroopSupplier supplier, string partyId,
        CharacterObject troop)
    {
        var controller = client.Container.Resolve<CoopBattleController>(
            new TypedParameter(typeof(IBattleTeamResolver), TeamResolverReturning(mainTeam, resolvedTeam)));
        var origin = CreateAllyOrigin(client, partyId, troop);
        QueueRecovery(supplier, origin);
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
        var instanceId = "recovery-" + Guid.NewGuid();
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
                var supplier = new CoopTroopSupplier(instanceId, side, client.ObjectManager, new BattleAgentBudget());
                supplier.SetReserve(new[] { new PartyReserve(AllyPartyId, 1, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                    sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
                using var fielder = CreateFielder(client, new AgentFormationAssigner(), new CasualtyAttributionMap(),
                    new BattleAgentBudget(), TeamResolverReturning(mainTeam, allyTeam),
                    Mock.Of<IBattleSession>(value => value.InstanceId == instanceId));
                var origin = CreateAllyOrigin(client, partyId, client.GetRegisteredObject<CharacterObject>(troopId));
                CoopTroopSupplierRegistry.Register(supplier);
                QueueRecovery(supplier, origin);

                fielder.FieldRecoverySide(side, 1, new Dictionary<Formation, bool>(), sideSpawnsHorses: false);

                var spawned = Assert.Single(mission.Agents, agent => agent.Origin == origin);
                assertSpawn(mainTeam, allyTeam, spawned, spawnFrameRequest);
            });
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(instanceId);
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

    // FieldRecoveryReserves reads only the spawn settings and side contexts; the constructor needs the native agent API.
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

    // These formation tests need a specific party on the origin without setting up a map event.
    internal static void QueueRecovery(CoopTroopSupplier supplier, CoopAgentOrigin origin)
    {
        var parties = (IList)AccessTools.Field(typeof(CoopTroopSupplier), "parties").GetValue(supplier)!;
        var party = parties.Cast<object>().Single(p =>
            (string)AccessTools.Field(p.GetType(), "PartyId").GetValue(p)! == origin.MapEventPartyId);
        AccessTools.Field(party.GetType(), "PendingRecovery").SetValue(party, new LinkedList<CoopAgentOrigin>(new[] { origin }));
    }
}
