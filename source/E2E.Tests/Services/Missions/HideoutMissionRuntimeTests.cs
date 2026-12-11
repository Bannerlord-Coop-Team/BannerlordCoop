using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Hideouts;
using Missions.Services.Network;
using Moq;
using SandBox.Missions.MissionLogics.Hideout;
using SandBox.Missions.MissionLogics;
using SandBox.Missions;
using SandBox.Objects.AreaMarkers;
using SandBox.Objects.Usables;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.MissionLogics;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public sealed class HideoutMissionRuntimeTests : MissionTestEnvironment
{
    private const string HostControllerId = "host";
    private const string LighterControllerId = "lighter";
    private const int SentrySeed = 7;
    private const int SignalFireUsePointId = 7;

    public HideoutMissionRuntimeTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void JoiningPlayer_CanOrderOwnTroopsWithoutTakingCommandOfAnotherPlayersFormation()
    {
        using var fixture = new MissionEngineFixture();
        var harmony = new Harmony($"hideout-orders.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(Formation), nameof(Formation.GetCountOfUnitsWithCondition)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(CountFormationUnits)));
        try
        {
            var client = Clients.Last();
            client.Call(() =>
            {
                var mission = fixture.CreateMission(client);
                var team = mission.AddTeam(BattleSideEnum.Attacker);
                var allyTeam = mission.AddTeam(BattleSideEnum.Attacker);
                mission.PlayerTeam = mission.AttackerTeam;
                var hero = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(team).Controller(AgentControllerType.Player));
                var ally = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(allyTeam).Controller(AgentControllerType.None));
                mission.MainAgent = hero;
                var ownFormation = team.GetFormation(FormationClass.Infantry);
                var allyFormation = allyTeam.GetFormation(FormationClass.Infantry);
                ally.Formation = allyFormation;
                allyFormation.PlayerOwner = ally;
                for (var index = 0; index < 3; index++)
                    mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(team).Controller(AgentControllerType.AI))
                        .Formation = ownFormation;
                var orders = ObjectHelper.SkipConstructor<OrderController>();
                orders.Owner = hero;
                Assert.False(orders.IsFormationSelectable(ownFormation));
                var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
                    Mock.Of<IMissionContext>(), null, null, true);
                AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mission.Shell);
                try
                {
                    logic.AssignTroopCommand();

                    Assert.Same(hero, ownFormation.PlayerOwner);
                    Assert.True(orders.IsFormationSelectable(ownFormation));
                    Assert.Equal(3, ownFormation.GetCountOfUnitsWithCondition(agent => agent.Health > 0));
                    Assert.False(orders.IsFormationSelectable(allyFormation));
                    Assert.Same(ally, allyFormation.PlayerOwner);
                    Assert.True(MockFormation.ForShell(ownFormation, out var own));
                    Assert.False(own.IsAIControlled);
                }
                finally { logic.OnRemoveBehavior(); }
            });
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static bool CountFormationUnits(Formation __instance, Func<Agent, bool> function, ref int __result)
    {
        __result = Mission.Current.Agents.Count(agent => agent.Formation == __instance && function(agent));
        return false;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void JoiningHero_NativeSpawnAcceptsBothAnAlliedPositionAndTheDefaultEntrance(bool direct, bool hasAlly)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.Last();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            var team = mission.AddTeam(BattleSideEnum.Attacker);
            mission.PlayerTeam = mission.AttackerTeam;
            if (hasAlly)
                mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(team)
                    .Controller(AgentControllerType.None).InitialPosition(new Vec3(20f, 30f, 2f))
                    .InitialDirection(new Vec2(0f, 1f)));
            var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
            var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
            var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
                Mock.Of<IMissionContext>(), defender, attacker, direct);
            AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mission.Shell);
            logic.Native = new PromotionController(() => { });
            logic.Native.Apply(HideoutPhase.Camp, null, InitialHideoutPopulation);
            var origin = Mock.Of<IAgentOriginBase>(value => value.Troop == Game.Current.PlayerTroop &&
                value.UniqueSeed == 101 && value.IsUnderPlayersCommand);
            try
            {
                // Run the real SpawnTroop; only engine agent creation and visual calls are replaced.
                logic.SpawnOrigins(new[] { origin }, returningHero: true);

                var hero = Assert.Single(mission.Agents, agent => agent.Origin == origin);
                Assert.Equal(AgentControllerType.Player, hero.Controller);
                Assert.Equal(hasAlly ? new Vec3(21f, 31f, 2f) : default, hero.Position);
                Assert.Equal(hasAlly ? new Vec2(0f, 1f) : default, hero.GetMovementDirection());
            }
            finally { logic.OnRemoveBehavior(); }
        }, new[]
        {
            AccessTools.Method(typeof(Agent), nameof(Agent.GetAgentFlags)),
            AccessTools.Method(typeof(Agent), nameof(Agent.SetAgentFlags)),
            AccessTools.Method(typeof(Agent), nameof(Agent.SetWatchState)),
            AccessTools.Method(typeof(Agent), nameof(Agent.WieldInitialWeapons)),
            AccessTools.Method(typeof(Agent), nameof(Agent.UpdateSpawnEquipmentAndRefreshVisuals)),
        });
    }

    [Fact]
    public void NativeAmbushLoadingFinished_LeavesTheDeploymentFinishToTheCoopLogic()
    {
        using var fixture = new MissionEngineFixture();
        var harmony = new Harmony($"hideout-loading-finished.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.OnInitialSpawnCompleted)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(RecordInitialSpawnCompleted)));
        initialSpawnCompletedCount = 0;
        try
        {
            Clients.First().Call(() =>
            {
                var mission = fixture.CreateMission(Clients.First());
                var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
                var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
                var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
                    Mock.Of<IMissionContext>(), defender, attacker, false);
                var native = new CoopHideoutAmbushController(logic, new IMissionTroopSupplier[] { logic.Defender, logic.Attacker });
                AccessTools.Field(typeof(Mission), "<MissionBehaviors>k__BackingField").SetValue(mission.Shell,
                    new List<MissionBehavior> { native });
                AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(native, mission.Shell);
                try
                {
                    // This hook runs at the end of mission loading, after AfterStart, before the co-op
                    // session has elected a host.
                    mission.Shell.AfterMissionLoadingFinished();
                    Assert.Equal(0, initialSpawnCompletedCount);
                }
                finally { logic.OnRemoveBehavior(); }
            });
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static int initialSpawnCompletedCount;
    private static bool RecordInitialSpawnCompleted() { initialSpawnCompletedCount++; return false; }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CampLeaderFalls_SurvivingRemoteHeroKeepsTheAttackerSideAlive(bool direct)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var attackerTeam = mock.AddTeam(BattleSideEnum.Attacker);
            mock.PlayerTeam = mock.AttackerTeam;
            var allyTeam = mock.AddTeam(BattleSideEnum.Attacker);
            var defenderTeam = mock.AddTeam(BattleSideEnum.Defender);
            var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
            var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
            var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), client.Resolve<IMessageBroker>(),
                Mock.Of<IMissionContext>(), defender, attacker, direct);
            AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mock.Shell);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "initialized").SetValue(logic, true);
            var suppliers = new IMissionTroopSupplier[] { logic.Defender, logic.Attacker };
            var native = direct ? (MissionLogic)new CoopHideoutAssaultController(logic, suppliers)
                : new CoopHideoutAmbushController(logic, suppliers);
            AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(native, mock.Shell);
            logic.Native = (ICoopHideoutNativeController)native;
            mock.Shell.MissionBehaviors.Add(logic);
            mock.Shell.MissionBehaviors.Add(native);
            logic.Native.Apply(HideoutPhase.Camp, null, InitialHideoutPopulation);

            var leader = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
            var joiningHero = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(allyTeam).Controller(AgentControllerType.None));
            var guard = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = leader;
            logic.OnAgentBuild(leader, null);
            logic.OnAgentBuild(joiningHero, null);
            logic.OnAgentBuild(guard, null);
            Assert.True(AgentMirror.TryGet(leader, out var fallen));
            fallen.IsActive = false;

            native.OnAgentRemoved(leader, guard, AgentState.Unconscious, default);
            Assert.False(logic.IsSideDepleted(BattleSideEnum.Attacker));
            Assert.False(logic.IsSideDepleted(BattleSideEnum.Defender));
            logic.WithLivingLeader(() => Assert.Same(joiningHero, mock.MainAgent));
            Assert.Same(leader, mock.MainAgent);

            logic.Native.Apply(HideoutPhase.Duel, guard, InitialHideoutPopulation);
            Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
            Assert.False(logic.ShouldResumeBossBattle(HideoutPhase.Duel));
            if (!direct)
                AssertNativeBattleEndUsesSpawnLogic(Assert.IsAssignableFrom<IMissionAgentSpawnLogic>(native), mock.Shell);
            Assert.Same(logic, mock.Shell.GetMissionBehavior<CoopHideoutMissionLogic>());
            logic.Native.Apply(HideoutPhase.Camp, guard, InitialHideoutPopulation);
            Assert.True(AgentMirror.TryGet(joiningHero, out var lastPlayer));
            lastPlayer.IsActive = false;
            Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
            logic.OnRemoveBehavior();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CampPlayerHeroFalls_TroopsStillAlive_LosesTheAttackerSide(bool direct)
    {
        var (_, _, heroIds) = SetupCoopBattleWithHeroes("first", "second");
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[0], out var playerHero));
            var mock = fixture.CreateMission(client);
            var (logic, native, attackerTeam, defenderTeam) = CreateHideout(mock, client.Resolve<IMessageBroker>(), direct, HideoutPhase.Camp);
            var leader = mock.SpawnAgent(new AgentBuildData(playerHero.CharacterObject).Team(attackerTeam).Controller(AgentControllerType.Player));
            var troop = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.AI));
            var guard = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = leader;
            foreach (var agent in new[] { leader, troop, guard }) logic.OnAgentBuild(agent, null);
            try
            {
                Assert.False(logic.IsSideDepleted(BattleSideEnum.Attacker));
                Assert.True(AgentMirror.TryGet(leader, out var fallen));
                fallen.IsActive = false;
                native.OnAgentRemoved(leader, guard, AgentState.Unconscious, default);

                Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
                Assert.False(logic.IsSideDepleted(BattleSideEnum.Defender));
                Assert.False(logic.ShouldResumeBossBattle(HideoutPhase.Camp));
                if (!direct)
                    AssertNativeBattleEndUsesSpawnLogic(Assert.IsAssignableFrom<IMissionAgentSpawnLogic>(native), mock.Shell);

                // The last guard falling with the leader still resumes the boss fight with the troops.
                Assert.True(AgentMirror.TryGet(guard, out var lastGuard));
                lastGuard.IsActive = false;
                Assert.True(logic.ShouldResumeBossBattle(HideoutPhase.Camp));
            }
            finally { logic.OnRemoveBehavior(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CampPlayerHeroFalls_AnotherPlayersHeroStillFighting_KeepsTheAttackerSide(bool direct)
    {
        var (_, _, heroIds) = SetupCoopBattleWithHeroes("first", "second");
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[0], out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[1], out var otherHero));
            var mock = fixture.CreateMission(client);
            var (logic, native, attackerTeam, defenderTeam) = CreateHideout(mock, client.Resolve<IMessageBroker>(), direct, HideoutPhase.Camp);
            var allyTeam = mock.AddTeam(BattleSideEnum.Attacker);
            var leader = mock.SpawnAgent(new AgentBuildData(playerHero.CharacterObject).Team(attackerTeam).Controller(AgentControllerType.Player));
            var other = mock.SpawnAgent(new AgentBuildData(otherHero.CharacterObject).Team(allyTeam).Controller(AgentControllerType.None));
            var troop = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.AI));
            var guard = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = leader;
            foreach (var agent in new[] { leader, other, troop, guard }) logic.OnAgentBuild(agent, null);
            try
            {
                Assert.True(AgentMirror.TryGet(leader, out var fallen));
                fallen.IsActive = false;
                native.OnAgentRemoved(leader, guard, AgentState.Unconscious, default);
                Assert.False(logic.IsSideDepleted(BattleSideEnum.Attacker));

                Assert.True(AgentMirror.TryGet(other, out var lastPlayer));
                lastPlayer.IsActive = false;
                Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
            }
            finally { logic.OnRemoveBehavior(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CampPlayerHeroNeverSpawned_TroopsStillAlive_KeepTheAttackerSide(bool direct)
    {
        SetupCoopBattleWithHeroes("first", "second");
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var (logic, _, attackerTeam, defenderTeam) = CreateHideout(mock, client.Resolve<IMessageBroker>(), direct, HideoutPhase.Camp);
            var troop = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.AI));
            var guard = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            foreach (var agent in new[] { troop, guard }) logic.OnAgentBuild(agent, null);
            try
            {
                Assert.False(logic.IsSideDepleted(BattleSideEnum.Attacker));
                Assert.True(AgentMirror.TryGet(troop, out var lastTroop));
                lastTroop.IsActive = false;
                Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
            }
            finally { logic.OnRemoveBehavior(); }
        });
    }

    [Fact]
    public void StagedBossReserve_SurvivesMigrationWithoutRespawningCampCasualties()
    {
        var (mapEventId, _) = SetupCoopBattle("first", "enemy");
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var battle));
            var party = battle.DefenderSide.Parties[0];
            Assert.True(Server.ObjectManager.TryGetId(party, out var partyId));
            var guard = Server.CreateRegisteredObject<CharacterObject>("hideout_guard");
            Assert.True(Server.ObjectManager.TryGetId(guard, out var guardId));
            var entries = Enumerable.Range(1, 5).Select(seed => new TroopReserveEntry(seed, guardId, 0, seed)).ToArray();
            var source = new CoopTroopSupplier(mapEventId, BattleSideEnum.Defender, Server.ObjectManager, null);
            source.SetReserve(new[] { new PartyReserve(partyId, 0, entries) }, 5, 0, 1000);
            var ledger = new HideoutStateLedger();
            var staged = new HideoutTroopSupplier(source, ledger);
            staged.Refresh(false);
            Assert.Equal(5, source.GetSuppliedByParty().Single().supplied);
            var camp = staged.SupplyTroops(3).ToArray();
            Assert.Equal(new[] { 1, 2, 3 }, camp.Select(origin => origin.UniqueSeed));
            foreach (var origin in camp) ledger.RecordSpawn(origin.UniqueSeed);

            var successorSource = new CoopTroopSupplier(mapEventId, BattleSideEnum.Defender, Server.ObjectManager, null);
            successorSource.SetReserve(new[] { new PartyReserve(partyId, 5, entries) }, 5, 0, 1000);
            var successor = new HideoutTroopSupplier(successorSource, ledger);
            successor.ResetForMigration();
            Assert.Equal(new[] { 4, 5 }, successor.SupplyTroops(20).Select(origin => origin.UniqueSeed));
            successor.Refresh(false);
            Assert.Empty(successor.SupplyTroops(20));
            Assert.Equal(5, successorSource.GetSuppliedByParty().Single().supplied);
        });
    }

    [Fact]
    public void ReturningHero_UsesItsConsumedDescriptorWithoutRefillingEscorts()
    {
        var (mapEventId, _) = SetupCoopBattle("returning", "enemy");
        RunWithSceneShims(() => Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var battle));
            var party = battle.AttackerSide.Parties[0];
            Assert.True(Server.ObjectManager.TryGetId(party, out var partyId));
            var hero = party.Party.LeaderHero.CharacterObject;
            Assert.True(Server.ObjectManager.TryGetId(hero, out var heroId));
            var entries = new[] { new TroopReserveEntry(1, heroId, 0) };
            var source = new CoopTroopSupplier(mapEventId, BattleSideEnum.Attacker, Server.ObjectManager, null);
            source.SetReserve(new[] { new PartyReserve(partyId, 1, entries) }, 1, 1, 1000);
            var ledger = new HideoutStateLedger();
            ledger.RecordSpawn(1);
            var supplied = new HideoutTroopSupplier(source, ledger);
            supplied.Refresh(false);
            Assert.Null(supplied.TakeHero(hero));
            Assert.Equal(1, supplied.TakeHero(hero, returningHero: true).UniqueSeed);
            Assert.True(ledger.WasSpawned(1));
            Assert.Empty(supplied.SupplyTroops(14));
            Assert.Equal(1, source.GetSuppliedByParty().Single().supplied);
        }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void StealthReentry_FreshMissionRecoversOnlyEscortsThatNeverSpawned(int previouslySpawned)
    {
        var (mapEventId, _) = SetupCoopBattle("returning", "staying");
        using var fixture = new MissionEngineFixture();
        RunWithSceneShims(() => Server.Call(() =>
        {
            var mission = fixture.CreateMission(Server);
            mission.AddTeam(BattleSideEnum.Attacker);
            mission.AddTeam(BattleSideEnum.Defender);
            mission.PlayerTeam = mission.AttackerTeam;
            mission.Shell._deploymentPlan = Mock.Of<IMissionDeploymentPlan>();
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetId(mapEvent.AttackerSide.Parties[0], out var partyId));
            var guard = Server.CreateRegisteredObject<CharacterObject>("returning_escort");
            using (new AllowedThread()) guard.StringId = "returning_escort";
            Assert.True(Server.ObjectManager.TryGetId(guard, out var guardId));
            var entries = Enumerable.Range(1, 5).Select(seed => new TroopReserveEntry(seed, guardId, 0, seed)).ToArray();
            var originalSource = new CoopTroopSupplier(mapEventId, BattleSideEnum.Attacker, Server.ObjectManager, null);
            originalSource.SetReserve(new[] { new PartyReserve(partyId, 0, entries) }, 5, 0, 1000);
            var originalLedger = new HideoutStateLedger();
            var original = new HideoutTroopSupplier(originalSource, originalLedger);
            original.Refresh(false);
            foreach (var origin in original.SupplyTroops(previouslySpawned)) originalLedger.RecordSpawn(origin.UniqueSeed);
            Assert.Equal(5, originalSource.GetSuppliedByParty().Single().supplied);

            // The campaign restores the consumed pointer; the old mission's pending list is gone.
            var returning = new CoopTroopSupplier(mapEventId, BattleSideEnum.Attacker, Server.ObjectManager, null);
            returning.SetReserve(new[] { new PartyReserve(partyId, 5, entries) }, 5, 0, 1000);
            var defender = new CoopTroopSupplier(mapEventId, BattleSideEnum.Defender, Server.ObjectManager, null);
            defender.SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
            var broker = Server.Resolve<IMessageBroker>();
            var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), broker,
                Mock.Of<IMissionContext>(), defender, returning, false);
            AttachHideoutLogic(logic, mission, Mock.Of<IBattleSession>(value => value.HasInstance &&
                !value.IsLocalHost && value.HostEpoch == 1 && value.InstanceId == RaidInstanceId && value.HostControllerId == "staying"));
            logic.Native = new PromotionController(() => { });
            try
            {
                logic.OnMissionTick(0.1f);
                Assert.False(logic.HasPhaseSnapshot);
                Assert.Empty(logic.Attacker.SupplyTroops(20));
                broker.Publish(this, State("staying", 1, 1, HideoutPhase.Stealth, originalLedger.GetSpawnedSeeds()));
                logic.OnMissionTick(0.1f);
                Assert.True(logic.HasPhaseSnapshot);
                Assert.Empty(mission.Agents);
                Assert.Equal(5 - previouslySpawned, logic.Attacker.NumTroopsNotSupplied);

                broker.Publish(this, State("staying", 1, 2, HideoutPhase.Camp, originalLedger.GetSpawnedSeeds()));
                logic.OnMissionTick(0.1f);
                Assert.Equal(Enumerable.Range(previouslySpawned + 1, 5 - previouslySpawned),
                    mission.Agents.Select(agent => agent.Origin.UniqueSeed).OrderBy(seed => seed));
                foreach (var agent in mission.Agents) logic.OnAgentBuild(agent, null);
                logic.OnMissionTick(0.1f);
                Assert.Equal(5 - previouslySpawned, mission.Agents.Count);
                Assert.Empty(logic.Attacker.SupplyTroops(20));
                Assert.Equal(5, returning.GetSuppliedByParty().Single().supplied);
            }
            finally { logic.OnRemoveBehavior(); }
        }, new[]
        {
            AccessTools.Method(typeof(Team), nameof(Team.SetIsEnemyOf)),
            AccessTools.Method(typeof(Mission), nameof(Mission.SetMissionMode)),
            AccessTools.Method(typeof(Agent), nameof(Agent.GetAgentFlags)),
            AccessTools.Method(typeof(Agent), nameof(Agent.SetAgentFlags)),
            AccessTools.Method(typeof(Agent), nameof(Agent.SetWatchState)),
            AccessTools.Method(typeof(Agent), nameof(Agent.WieldInitialWeapons)),
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StealthPromotion_RealAmbushKeepsFifteenSecondsAndElapsedCountdown(bool existingShortCounter)
    {
        using var fixture = new MissionEngineFixture();
        var harmony = new Harmony($"hideout-stealth-clock.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.PropertyGetter(typeof(Mission), nameof(Mission.CurrentTime)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(StealthMissionTime)) { priority = Priority.First });
        harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.SetMissionMode)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(SetTestMissionMode)));
        harmony.Patch(AccessTools.Method(typeof(StealthFailCounterMissionLogic), nameof(StealthFailCounterMissionLogic.ShowMissionFailedPopup)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(RecordStealthFailure)) { priority = Priority.First });
        try
        {
            RunWithSceneShims(() => Clients.First().Call(() =>
            {
                var mission = fixture.CreateMission(Clients.First());
                mission.Shell._deploymentPlan = Mock.Of<IMissionDeploymentPlan>();
                var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
                var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
                attacker.SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
                defender.SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
                var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
                    Mock.Of<IMissionContext>(), defender, attacker, false);
                var counter = new StealthFailCounterMissionLogic();
                var native = new CoopHideoutAmbushController(logic, new IMissionTroopSupplier[] { logic.Defender, logic.Attacker });
                native._overriddenHideoutBossCharacterObject = (CharacterObject)Game.Current.PlayerTroop;
                AccessTools.Field(typeof(Mission), "<MissionBehaviors>k__BackingField").SetValue(mission.Shell,
                    new List<MissionBehavior> { counter, native });
                foreach (var behavior in mission.Shell.MissionBehaviors)
                    AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(behavior, mission.Shell);
                stealthClock = 10f;
                stealthFailureCount = 0;
                if (existingShortCounter) counter._failCounter = new TaleWorlds.Core.Timer(stealthClock, 5f);
                try
                {
                    // Scene placement is omitted; the ambush initialization and native counter ticks run normally.
                    mission.Shell._missionMode = MissionMode.Stealth;
                    native.Apply(HideoutPhase.Stealth, null, 0);
                    Assert.Same(counter, mission.Shell.GetMissionBehavior<StealthFailCounterMissionLogic>());
                    Assert.Same(native, mission.Shell.GetMissionBehavior<CoopHideoutAmbushController>());
                    native.Initialize(authority: false, migration: false);
                    Assert.Equal(15f, counter.FailCounterSeconds);
                    Assert.Equal(HideoutPhase.Stealth, native.Phase);
                    counter._alarmedAgents.Add(ObjectHelper.SkipConstructor<Agent>());
                    counter.OnMissionTick(0f);
                    stealthClock = 14f;
                    counter.OnMissionTick(4f);
                    var started = counter._failCounter.StartTime;
                    native.Initialize(authority: true, migration: true);
                    Assert.Equal(started, counter._failCounter.StartTime);
                    Assert.Equal(15f, counter._failCounter.Duration);
                    stealthClock = 15f;
                    counter.OnMissionTick(1f);
                    Assert.Equal(0, stealthFailureCount);
                    stealthClock = 24.9f;
                    counter.OnMissionTick(9.9f);
                    Assert.Equal(0, stealthFailureCount);
                    stealthClock = 25f;
                    counter.OnMissionTick(0.1f);
                    Assert.Equal(1, stealthFailureCount);
                }
                finally { native.OnEndMission(); logic.OnRemoveBehavior(); }
            }, new[] { AccessTools.Method(typeof(HideoutAmbushMissionController), "InitializeMission") }));
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    [Fact]
    public void PeerFailCounter_FollowsTheHostsAlarmedSentriesAndCountdown()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.Last();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            var team = mission.AddTeam(BattleSideEnum.Defender);
            var origin = Mock.Of<IAgentOriginBase>(value => value.Troop == Game.Current.PlayerTroop && value.UniqueSeed == 7);
            var sentry = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(team).TroopOrigin(origin)
                .Controller(AgentControllerType.None));
            var counter = new StealthFailCounterMissionLogic { FailCounterSeconds = 15f };

            // The sentry's AI is idle on a peer, so only the host's snapshot can start the countdown.
            CoopHideoutAmbushController.ApplyFailCounter(counter, FailCounterState(alarmed: true, elapsed: 4f), mission.Agents, 10f);
            Assert.True(counter.IsActive);
            Assert.Same(sentry, Assert.Single(counter._alarmedAgents));
            Assert.Equal(6f, counter._failCounter.StartTime);
            Assert.Equal(4f, counter.FailCounterElapsedTime);
            Assert.Equal(15f, counter._failCounter.Duration);

            // An idle host countdown stops the bar even while the sentry is still alarmed.
            CoopHideoutAmbushController.ApplyFailCounter(counter,
                FailCounterState(alarmed: true, elapsed: CoopHideoutAmbushController.FailCounterNotRunning), mission.Agents, 11f);
            Assert.False(counter.IsActive);
            Assert.Null(counter._failCounter);

            CoopHideoutAmbushController.ApplyFailCounter(counter,
                FailCounterState(alarmed: false, elapsed: CoopHideoutAmbushController.FailCounterNotRunning), mission.Agents, 12f);
            Assert.False(counter.IsActive);
            Assert.Empty(counter._alarmedAgents);
            Assert.Null(counter._failCounter);
        });
    }

    private static NetworkHideoutState FailCounterState(bool alarmed, float elapsed)
        => new("raid", "host", 1, 1, HideoutPhase.Stealth, 0, 0, null, BattleSideEnum.None, 25,
            defenders: new[] { new HideoutDefenderState(7, 0, alarmed, -1, false) }, failCounterElapsed: elapsed);

    [Fact]
    public void BossCutscene_MovesAPeersHeroBehindTheLeaderOnceTheCutsceneEnds()
    {
        RunBossCutscene((hero, _, leader, boss) =>
        {
            var join = new HideoutBossSceneJoin();
            join.Tick(HideoutPhase.Cinematic, hero, leader, boss, new[] { hero });
            Assert.Equal(default, hero.Position);
            join.Tick(HideoutPhase.Conversation, hero, leader, boss, new[] { hero });
            Assert.Equal(HideoutBossSceneJoin.BehindLeader(leader.Position, boss.Position, 0), hero.Position);

            // The player may walk off afterwards without being pulled back.
            hero.TeleportToPosition(new Vec3(50f, 50f, 1f));
            join.Tick(HideoutPhase.Conversation, hero, leader, boss, new[] { hero });
            Assert.Equal(new Vec3(50f, 50f, 1f), hero.Position);
        });
    }

    [Fact]
    public void BossCutscene_GivesEachPeerItsOwnSlotBehindTheLeader()
    {
        RunBossCutscene((hero, peer, leader, boss) =>
        {
            var playerHeroes = new[] { leader, peer, hero };
            foreach (var player in new[] { hero, peer })
            {
                var join = new HideoutBossSceneJoin();
                join.Tick(HideoutPhase.Cinematic, player, leader, boss, playerHeroes);
                join.Tick(HideoutPhase.Conversation, player, leader, boss, playerHeroes);
            }
            // The leader heads the row and takes no slot, so the peer is first and the hero second.
            Assert.Equal(HideoutBossSceneJoin.BehindLeader(leader.Position, boss.Position, 0), peer.Position);
            Assert.Equal(HideoutBossSceneJoin.BehindLeader(leader.Position, boss.Position, 1), hero.Position);
        });
    }

    [Fact]
    public void BossCutscene_PlayerArrivingAfterTheCutscene_KeepsItsSpawn()
    {
        RunBossCutscene((hero, _, leader, boss) =>
        {
            new HideoutBossSceneJoin().Tick(HideoutPhase.BossBattle, hero, leader, boss, new[] { hero });
            Assert.Equal(default, hero.Position);
        });
    }

    [Fact]
    public void BossCutscene_WithNoLeader_SpreadsTheHeroBesideTheBossPastEveryLowerSeededHero()
    {
        RunBossCutscene((hero, peer, absentLeader, boss) =>
        {
            var join = new HideoutBossSceneJoin();
            var playerHeroes = new[] { absentLeader, peer, hero };
            join.Tick(HideoutPhase.Cinematic, hero, null, boss, playerHeroes);
            join.Tick(HideoutPhase.Conversation, hero, null, boss, playerHeroes);
            // Both lower seeds count, so the hero takes slot 2: one spacing to the boss's right, which is west here.
            Assert.Equal(new Vec3(10f - HideoutBossSceneJoin.SideSpacing, 20f - HideoutBossSceneJoin.DistanceFromBoss, 1f), hero.Position);
        });
    }

    // Seeds rise from leader (0) to peer (5) to hero (10).
    private void RunBossCutscene(Action<Agent, Agent, Agent, Agent> test)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.Last();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            var attackers = mission.AddTeam(BattleSideEnum.Attacker);
            var hero = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackers).TroopOrigin(SeededOrigin(10)));
            var peer = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackers).TroopOrigin(SeededOrigin(5))
                .Controller(AgentControllerType.None));
            var leader = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackers).TroopOrigin(SeededOrigin(0))
                .Controller(AgentControllerType.None).InitialPosition(new Vec3(10f, 10f, 1f)));
            var boss = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(mission.AddTeam(BattleSideEnum.Defender))
                .Controller(AgentControllerType.None).InitialPosition(new Vec3(10f, 20f, 1f)).InitialDirection(new Vec2(0f, -1f)));
            test(hero, peer, leader, boss);
        });
    }

    private static IAgentOriginBase SeededOrigin(int seed)
        => Mock.Of<IAgentOriginBase>(value => value.Troop == Game.Current.PlayerTroop && value.UniqueSeed == seed);

    [Fact]
    public void LostRaid_PeerCanLeaveWithBanditsStillNearby()
    {
        var (_, partyIds, _) = SetupCoopBattleWithHeroes(HostControllerId, "joiner");
        var joiner = Clients.Last();
        using var fixture = new MissionEngineFixture();
        // The engine reads agent hostility from the team relation the stand-down clears.
        fixture.UseProximityAgentApi(() => raidHostile);
        var harmony = new Harmony($"hideout-lost-raid.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.SetMissionMode)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(SetTestMissionMode)));
        // The mock engine has no team relations, so track the raid's attacker/defender hostility here.
        harmony.Patch(AccessTools.Method(typeof(Team), nameof(Team.IsEnemyOf)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(ReadRaidHostility)));
        harmony.Patch(AccessTools.Method(typeof(Team), nameof(Team.SetIsEnemyOf)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(WriteRaidHostility)));
        try
        {
            joiner.Call(() => RunWithSceneShims(() =>
            {
                var previousMainParty = Campaign.Current.MainParty;
                Campaign.Current.MainParty = joiner.GetRegisteredObject<MobileParty>(partyIds[1]);
                Assert.NotNull(MapEvent.PlayerMapEvent);
                var mock = fixture.CreateMission(joiner);
                var (logic, _, attackerTeam, defenderTeam) = CreateHideout(mock, joiner.Resolve<IMessageBroker>(), direct: false, HideoutPhase.Stealth);
                var battle = AttachHideoutLogic(logic, mock, Mock.Of<IBattleSession>(value => value.HasInstance &&
                    value.InstanceId == RaidInstanceId && value.HostControllerId == HostControllerId && value.HostEpoch == 1));
                var endLogic = AttachBattleEndLogic(mock, battle);
                raidTeams = (attackerTeam, defenderTeam);
                raidHostile = true;
                foreach (var source in new[] { "attackerSource", "defenderSource" })
                    ((CoopTroopSupplier)AccessTools.Field(typeof(CoopHideoutMissionLogic), source).GetValue(logic))
                        .SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
                var hero = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
                Assert.True(AgentMirror.TryGet(hero, out var heroMirror));
                NativeAgentFields.BackForProximityCheck(hero, heroMirror);
                mock.Shell._mainAgent = mock.MainAgent = hero;
                var bandit = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.None));
                Assert.True(AgentMirror.TryGet(bandit, out var banditMirror));
                NativeAgentFields.BackForProximityCheck(bandit, banditMirror);
                mock.NearbyAgent = bandit;
                try
                {
                    joiner.Resolve<IMessageBroker>().Publish(this, new NetworkHideoutState(RaidInstanceId, HostControllerId, 1, 1,
                        HideoutPhase.Resolved, 0, 0, null, BattleSideEnum.Defender, InitialHideoutPopulation));
                    logic.OnMissionTick(0.1f);

                    Assert.False(attackerTeam.IsEnemyOf(defenderTeam));
                    Assert.True(logic.IsSideDepleted(BattleSideEnum.Attacker));
                    // Native CheckMissionEnded sets this once the end check sees the depleted attackers.
                    mock.Shell._missionEnded = true;
                    Assert.True(bandit.IsActive());
                    Assert.Equal(BattleEndLogic.ExitResult.True, endLogic.TryExit());
                    Assert.True(mock.EndMissionCalled);
                }
                finally
                {
                    logic.OnRemoveBehavior();
                    Campaign.Current.MainParty = previousMainParty;
                    raidTeams = default;
                }
            }));
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static (Team attackers, Team defenders) raidTeams;
    private static bool raidHostile;
    private static bool IsRaidPair(Team a, Team b)
        => raidTeams.attackers != null && ((a, b) == raidTeams || (b, a) == raidTeams);
    private static bool ReadRaidHostility(Team __instance, Team __0, ref bool __result)
    {
        if (!IsRaidPair(__instance, __0)) return true;
        __result = raidHostile;
        return false;
    }
    private static bool WriteRaidHostility(Team __instance, Team __0, bool __1)
    {
        if (!IsRaidPair(__instance, __0)) return true;
        raidHostile = __1;
        return false;
    }

    [Fact]
    public void SignalFire_LitWhileASentryStillGuardsIt_CallsTheTroopsAndFadesTheSentry()
    {
        using var fixture = new MissionEngineFixture();
        var harmony = new Harmony($"hideout-signal-fire.{Guid.NewGuid()}");
        PatchAlarmFlags(harmony);
        try
        {
            RunWithSceneShims(() => Clients.First().Call(() =>
            {
                var (logic, native, hero, sentry) = CreateSignalFireRaid(fixture, Clients.First(), Mock.Of<IMissionContext>(),
                    isLocalHost: true, sentryGuardsFire: true);
                // HideoutRogueryXpTests covers the ghost bonus.
                native._isClearedAsGhost = false;
                var area = native._stealthAreaData.Single();
                var marker = area.StealthAreaMarkers.Keys.Single();
                var reinforcedMarkers = new List<StealthAreaMarker>();
                Mission.Current.GetMissionBehavior<CoopHideoutStealthAreaLogic>().SpawnReinforcementAllyTroopsEvent += (_, calledMarker) =>
                {
                    reinforcedMarkers.Add(calledMarker);
                    return new MBList<Agent>();
                };

                native.OnObjectUsed(hero, area.StealthAreaUsePoint);

                Assert.Equal(new[] { marker }, reinforcedMarkers);
                Assert.Equal(HideoutPhase.CallingTroops, native.Phase);
                Assert.False(sentry.IsActive());
                // Other players fade the sentry through this seed in the next HiddenSeeds snapshot.
                Assert.Contains(SentrySeed, (HashSet<int>)AccessTools.Field(typeof(CoopHideoutMissionLogic), "hidden").GetValue(logic));
                logic.OnRemoveBehavior();
            }));
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    /// <summary>Puts the ambush in stealth with one signal fire guarded by <paramref name="sentries"/>, wired the way native wires its stealth areas.</summary>
    internal static (CoopHideoutStealthAreaLogic areaLogic, StealthAreaUsePoint fire, StealthAreaMarker marker) AttachSignalFire(
        MockMission mission, CoopHideoutAmbushController native, params Agent[] sentries)
    {
        var areaLogic = new CoopHideoutStealthAreaLogic { Mission = mission.Shell };
        mission.Shell.MissionBehaviors.Add(areaLogic);
        // native OnObjectUsed completes the current objective
        native._missionObjectiveLogic = new MissionObjectiveLogic();
        mission.Shell._missionMode = MissionMode.Stealth;
        // Native's ambush controller and area logic each keep their own copy of the area's sentries.
        var fire = ObjectHelper.SkipConstructor<StealthAreaUsePoint>();
        var marker = ObjectHelper.SkipConstructor<StealthAreaMarker>();
        native._stealthAreaData.Add(SignalFireArea(fire, marker, sentries));
        areaLogic._stealthAreaData.Add(SignalFireArea(fire, marker, sentries));
        return (areaLogic, fire, marker);
    }

    internal static StealthAreaMissionLogic.StealthAreaData SignalFireArea(StealthAreaUsePoint fire, StealthAreaMarker marker, params Agent[] sentries)
    {
        var area = ObjectHelper.SkipConstructor<StealthAreaMissionLogic.StealthAreaData>();
        AccessTools.Field(typeof(StealthAreaMissionLogic.StealthAreaData), nameof(area.StealthAreaUsePoint)).SetValue(area, fire);
        AccessTools.Field(typeof(StealthAreaMissionLogic.StealthAreaData), nameof(area.StealthAreaMarkers))
            .SetValue(area, new Dictionary<StealthAreaMarker, List<Agent>> { [marker] = sentries.ToList() });
        return area;
    }

    private static float stealthClock;
    private static int stealthFailureCount;
    private static bool StealthMissionTime(ref float __result) { __result = stealthClock; return false; }
    private static bool RecordStealthFailure() { stealthFailureCount++; return false; }
    private static bool SetTestMissionMode(Mission __instance, MissionMode newMode)
    {
        __instance._missionMode = newMode;
        return false;
    }

    private static CoopBattleController AttachHideoutLogic(CoopHideoutMissionLogic logic, MockMission mission, IBattleSession session)
    {
        AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mission.Shell);
        var battle = AttachBattle(logic, session);
        AccessTools.Field(typeof(CoopHideoutMissionLogic), "deployed").SetValue(logic, true);
        AccessTools.Field(typeof(CoopHideoutMissionLogic), "heroEntered").SetValue(logic, true);
        return battle;
    }

    [Fact]
    public void RemoteSignalFire_TurnedDownWhileTheHostIsInCombat_CanBeLitAgain()
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        var lighter = Clients.Skip(1).First();
        SetControllerId(host, HostControllerId);
        SetControllerId(lighter, LighterControllerId);
        var harmony = new Harmony($"hideout-remote-fire.{Guid.NewGuid()}");
        PatchAlarmFlags(harmony);
        // ReopenSignalFire's EnableStealthAreaUsePoint shows the fire's highlight entity, which a skip-constructed fire doesn't have.
        harmony.Patch(AccessTools.Method(typeof(WeakGameEntity), nameof(WeakGameEntity.SetVisibilityExcludeParents)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(SkipNativeVisibility)));
        CoopHideoutMissionLogic hostLogic = null, lighterLogic = null;
        try
        {
            RunWithSceneShims(() =>
            {
                CoopHideoutAmbushController hostNative = null;
                StealthAreaUsePoint lighterFire = null;
                Agent lighterHero = null;
                host.Call(() =>
                {
                    var hostMissionContext = Mock.Of<IMissionContext>(
                        context => context.ControllersInMission == new[] { LighterControllerId });
                    (hostLogic, hostNative, _, var sentry) = CreateSignalFireRaid(fixture, host, hostMissionContext,
                        isLocalHost: true, connectToMesh: true);
                    // A sentry away from the fire has spotted someone, which native counts as combat.
                    Assert.True(AgentMirror.TryGet(sentry, out var mirror));
                    mirror.IsAlarmed = true;
                });
                lighter.Call(() =>
                {
                    (lighterLogic, var lighterNative, lighterHero, _) = CreateSignalFireRaid(fixture, lighter,
                        Mock.Of<IMissionContext>(), isLocalHost: false, connectToMesh: true);
                    lighterFire = lighterNative._stealthAreaData.Single().StealthAreaUsePoint;
                    // What the fire's own OnUse does before native passes the use on to the mission behaviors.
                    lighterFire._isAlreadyUsed = true;
                    lighterNative.OnObjectUsed(lighterHero, lighterFire);
                });

                host.Call(() => Assert.Equal(HideoutPhase.Stealth, hostNative.Phase));
                lighter.Call(() => Assert.True(lighterFire.IsUsableByAgent(lighterHero)));
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            host.Call(() => hostLogic?.OnRemoveBehavior());
            lighter.Call(() => lighterLogic?.OnRemoveBehavior());
        }
    }

    // A stealth raid with one signal fire and one live sentry, guarding that fire or standing elsewhere.
    private static (CoopHideoutMissionLogic logic, CoopHideoutAmbushController native, Agent hero, Agent sentry) CreateSignalFireRaid(
        MissionEngineFixture fixture, EnvironmentInstance client, IMissionContext missionContext, bool isLocalHost,
        bool sentryGuardsFire = false, bool connectToMesh = false)
    {
        var mission = connectToMesh ? CreateConnectedMission(fixture, client, RaidInstanceId) : fixture.CreateMission(client);
        var (logic, nativeLogic, attackerTeam, defenderTeam) = CreateHideout(mission, client.Resolve<IMessageBroker>(), direct: false,
            HideoutPhase.Camp, client.Resolve<IBattleNetwork>(), missionContext);
        var native = (CoopHideoutAmbushController)nativeLogic;
        var hero = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
        // Only the battle host drives sentry AI. Peers see a puppet with no AI controller.
        var sentry = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam)
            .Controller(isLocalHost ? AgentControllerType.AI : AgentControllerType.None)
            .TroopOrigin(Mock.Of<IAgentOriginBase>(value => value.Troop == Game.Current.PlayerTroop && value.UniqueSeed == SentrySeed)));
        mission.MainAgent = hero;
        var ownControllerId = isLocalHost ? HostControllerId : LighterControllerId;
        var session = Mock.Of<IBattleSession>(value =>
            value.IsLocalHost == isLocalHost &&
            value.InstanceId == RaidInstanceId &&
            value.HostControllerId == HostControllerId &&
            value.OwnControllerId == ownControllerId);
        AttachHideoutLogic(logic, mission, session);
        native.Apply(HideoutPhase.Stealth, null, InitialHideoutPopulation);

        var guards = sentryGuardsFire ? new[] { sentry } : Array.Empty<Agent>();
        var (_, fire, _) = AttachSignalFire(mission, native, guards);
        // Each peer's fire has the same mission object id.
        fire.Id = new MissionObjectId(SignalFireUsePointId);
        fire._isEnabled = true;
        return (logic, native, hero, sentry);
    }

    // Supply alarm flags for headless agents so StealthAreaMissionLogic can read the arranged combat state.
    internal static void PatchAlarmFlags(Harmony harmony)
    {
        harmony.Patch(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.AIStateFlags)),
            prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(ReadTestAlarmFlags)));
        harmony.Patch(AccessTools.Method(typeof(Agent), nameof(Agent.SetAlarmState)),
            postfix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(ReportAlarmChange)));
    }

    private static bool ReadTestAlarmFlags(Agent __instance, ref Agent.AIStateFlag __result)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        __result = mirror.IsAlarmed ? Agent.AIStateFlag.Alarmed : default;
        return false;
    }

    // The mock engine does not report alarm changes to mission behaviors.
    private static void ReportAlarmChange(Agent __instance, Agent.AIStateFlag alarmStateFlag)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return;
        bool isAlarmed = alarmStateFlag == Agent.AIStateFlag.Alarmed;
        if (mirror.IsAlarmed == isAlarmed) return;
        mirror.IsAlarmed = isAlarmed;
        __instance.OnAgentAlarmedStateChanged(alarmStateFlag);
    }

    private static bool SkipNativeVisibility() => false;

    [Fact]
    public void PromotionDuringDuel_RestoresOtherPlayersBeforeResumingTheGroupFight()
    {
        using var fixture = new MissionEngineFixture();
        RunWithSceneShims(() => Clients.First().Call(() =>
        {
            var mission = fixture.CreateMission(Clients.First());
            var team = mission.AddTeam(BattleSideEnum.Attacker);
            var player = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(Team.Invalid).Controller(AgentControllerType.None));
            mission.MainAgent = player;
            var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
            var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
            attacker.SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
            defender.SetReserve(Array.Empty<PartyReserve>(), 0, 0, 1000);
            var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
                Mock.Of<IMissionContext>(), defender, attacker, false);
            AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mission.Shell);
            AttachBattle(logic,
                Mock.Of<IBattleSession>(value => value.HasInstance && value.IsLocalHost && value.HostEpoch == 2 && value.InstanceId == RaidInstanceId));
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "initialized").SetValue(logic, true);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "deployed").SetValue(logic, true);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "heroEntered").SetValue(logic, true);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "authorityEpoch").SetValue(logic, 1);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "lastPhase").SetValue(logic, HideoutPhase.BossBattle);
            AccessTools.Field(typeof(CoopHideoutMissionLogic), "snapshotTimer").SetValue(logic, 100f);
            var teams = (Dictionary<Agent, Team>)AccessTools.Field(typeof(CoopHideoutMissionLogic), "spectatorTeams").GetValue(logic);
            var controllers = (Dictionary<Agent, AgentControllerType>)AccessTools.Field(typeof(CoopHideoutMissionLogic), "spectatorControllers").GetValue(logic);
            teams.Add(player, team);
            controllers.Add(player, AgentControllerType.Player);
            var native = new PromotionController(() =>
            {
                Assert.Same(team, player.Team);
                Assert.Equal(AgentControllerType.Player, player.Controller);
            });
            logic.Native = native;
            logic.OnMissionTick(0.1f);
            Assert.True(native.Resumed);
            Assert.Empty(teams);
            Assert.Empty(controllers);
            logic.OnRemoveBehavior();
        }));
    }

    private sealed class PromotionController : ICoopHideoutNativeController
    {
        private readonly Action onResume;
        public PromotionController(Action onResume) => this.onResume = onResume;
        public HideoutPhase Phase { get; private set; } = HideoutPhase.Duel;
        public Agent Boss => null;
        public bool Resumed { get; private set; }
        public void Initialize(bool authority, bool migration) { }
        public void TickAuthority(float dt) { }
        public void Apply(HideoutPhase phase, Agent boss, int initialPopulation) => Phase = phase;
        public void ResumeBossBattle()
        {
            onResume();
            Resumed = true;
            Phase = HideoutPhase.BossBattle;
        }
    }

    internal static void RunWithSceneShims(Action action)
    {
        var harmony = new Harmony($"hideout-runtime.{Guid.NewGuid()}");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents"),
                prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(SkipScriptCache)));
            harmony.Patch(AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.Name)),
                prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(PartyName)));
            harmony.Patch(AccessTools.Method(typeof(Agent), nameof(Agent.SetTeam)),
                prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(SetTeam)));
            action();
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static bool SkipScriptCache() => false;

    private static void AssertNativeBattleEndUsesSpawnLogic(IMissionAgentSpawnLogic spawnLogic, Mission mission)
    {
        var harmony = new Harmony($"hideout-end-check.{Guid.NewGuid()}");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(MBCommon), nameof(MBCommon.GetTotalMissionTime)),
                prefix: new HarmonyMethod(typeof(HideoutMissionRuntimeTests), nameof(FixedMissionTime)));
            var end = new BattleEndLogic();
            AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(end, mission);
            end.OnBehaviorInitialize();
            Assert.Same(spawnLogic, end._missionAgentSpawnLogic);
            end._canCheckForEndConditionSiege = true;
            end.ChangeCanCheckForEndCondition(true);
            end.CheckIsEnemySideRetreatingOrOneSideDepleted();
            Assert.True(end._isPlayerSideDepleted);
            Assert.False(end._isEnemySideDepleted);
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static bool FixedMissionTime(ref float __result)
    {
        __result = 0f;
        return false;
    }
    private static bool SetTeam(Agent __instance, Team team)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.Team = team;
        return false;
    }
    private static bool PartyName(ref TextObject __result)
    {
        __result = new TextObject("Hideout test party");
        return false;
    }

    internal static NetworkHideoutState State(string host, int epoch, long revision, HideoutPhase phase, params int[] seeds)
        => new(RaidInstanceId, host, epoch, revision, phase, 0, 0, seeds, BattleSideEnum.None, InitialHideoutPopulation);
}

/// <summary>Hideout runtime rules that only need mocks and skip-ctor game objects, so no game instances.</summary>
public sealed class HideoutMissionLogicTests
{
    [Theory]
    [InlineData(CoopHideoutAmbushController.FailCounterNotRunning)]
    [InlineData(0f)]
    [InlineData(7.5f)]
    public void StateSnapshot_RoundTripKeepsTheFailCountdown(float elapsed)
    {
        var original = new NetworkHideoutState("raid", "host", 1, 2, HideoutPhase.Stealth, 0, 0, null, BattleSideEnum.None, 25,
            failCounterElapsed: elapsed);
        using var stream = new System.IO.MemoryStream();
        ProtoBuf.Serializer.Serialize(stream, original);
        stream.Position = 0;

        Assert.Equal(elapsed, ProtoBuf.Serializer.Deserialize<NetworkHideoutState>(stream).FailCounterElapsed);
    }

    [Theory]
    [InlineData(0, 10f)]
    [InlineData(1, 9f)]
    [InlineData(2, 11f)]
    [InlineData(3, 8f)]
    [InlineData(4, 12f)]
    public void BossSceneSlot_IsBehindTheLeaderInARowFilledOutwardFromTheCentre(int slotIndex, float expectedX)
    {
        // The boss is due north of the leader, so behind is south and the row of slots runs east to west.
        var slot = HideoutBossSceneJoin.BehindLeader(new Vec3(10f, 10f, 1f), new Vec3(10f, 20f, 1f), slotIndex);

        Assert.Equal(expectedX, slot.x, 3);
        Assert.Equal(10f - HideoutBossSceneJoin.DistanceBehindLeader, slot.y, 3);
        Assert.Equal(1f, slot.z, 3);
    }

    [Fact]
    public void NativeAmbushAfterStart_DoesNotConsumeOrSpawnBeforeMissionReadiness()
    {
        var attacker = new CoopTroopSupplier("raid", BattleSideEnum.Attacker, null, null);
        var defender = new CoopTroopSupplier("raid", BattleSideEnum.Defender, null, null);
        var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
            Mock.Of<IMissionContext>(), defender, attacker, false);
        var native = new CoopHideoutAmbushController(logic,
            new IMissionTroopSupplier[] { logic.Defender, logic.Attacker });
        logic.Native = native;
        native.AfterStart();
        native.OnMissionTick(1f);
        Assert.Equal(HideoutPhase.Waiting, native.Phase);
        Assert.False(native._isMissionInitialized);
        Assert.False(attacker.IsPopulated);
        Assert.False(defender.IsPopulated);
    }

    [Fact]
    public void NativeAmbushBossPadding_NeverClonesOutsideTheAuthoritativeReserve()
    {
        var attacker = new CoopTroopSupplier("raid", BattleSideEnum.Attacker, null, null);
        var defender = new CoopTroopSupplier("raid", BattleSideEnum.Defender, null, null);
        var logic = new CoopHideoutMissionLogic(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
            Mock.Of<IMissionContext>(), defender, attacker, false);
        var native = new CoopHideoutAmbushController(logic, new IMissionTroopSupplier[] { logic.Defender, logic.Attacker });
        native._allEnemyTroops = new List<IAgentOriginBase> { Mock.Of<IAgentOriginBase>(), Mock.Of<IAgentOriginBase>() };
        int requested = 4;
        HideoutBossReservePatch.Prefix(native, ref requested);
        Assert.Equal(2, requested);
        native._allEnemyTroops.Clear();
        HideoutBossReservePatch.Prefix(native, ref requested);
        Assert.Equal(0, requested);
        logic.OnRemoveBehavior();
    }

    [Fact]
    public void NativeAreaUse_DoesNotInvokeTheHostOnlyReinforcementDelegateOnAPeer()
    {
        HideoutMissionRuntimeTests.RunWithSceneShims(() =>
        {
            var area = new CoopHideoutStealthAreaLogic();
            area.SpawnReinforcementAllyTroopsEvent += (_, _) => throw new InvalidOperationException("Uninitialized native supplier used");
            area.OnObjectUsed(null, ObjectHelper.SkipConstructor<StealthAreaUsePoint>());
        });
    }

    [Fact]
    public void NativeAreaSentryRemoval_AcceptsAKillWithoutTheLocalMainHero()
    {
        HideoutMissionRuntimeTests.RunWithSceneShims(() =>
        {
            var areaLogic = new CoopHideoutStealthAreaLogic();
            var marker = ObjectHelper.SkipConstructor<StealthAreaMarker>();
            var killed = ObjectHelper.SkipConstructor<Agent>();
            var surviving = ObjectHelper.SkipConstructor<Agent>();
            var area = HideoutMissionRuntimeTests.SignalFireArea(null, marker, killed, surviving);
            areaLogic._stealthAreaData.Add(area);
            areaLogic.OnAgentRemoved(killed, null, AgentState.Killed, default);
            Assert.Equal(new[] { surviving }, area.StealthAreaMarkers[marker]);
        });
    }

    [Theory]
    [InlineData((int)HideoutPhase.Stealth, false)]
    [InlineData((int)HideoutPhase.Camp, true)]
    [InlineData((int)HideoutPhase.CallingTroops, true)]
    [InlineData((int)HideoutPhase.Duel, true)]
    [InlineData((int)HideoutPhase.Resolved, false)]
    public void LateAmbushJoin_SpawnsEscortsOnlyWhenTheNativeFightHasCalledThem(int phase, bool expected)
        => Assert.Equal(expected, CoopHideoutMissionLogic.ShouldSpawnEscorts(false, (HideoutPhase)phase));

    [Fact]
    public void PhaseReplay_RejectsOldHostAndRetainsSpawnIdentityAcrossMigration()
    {
        var ledger = new HideoutStateLedger();
        var initial = HideoutMissionRuntimeTests.State("first", 1, 3, HideoutPhase.Camp, 10, 11);
        Assert.True(ledger.TryAccept(initial, "raid", "first", 1));
        Assert.False(ledger.TryAccept(HideoutMissionRuntimeTests.State("other", 1, 4, HideoutPhase.Resolved), "raid", "first", 1));
        Assert.False(ledger.TryAccept(HideoutMissionRuntimeTests.State("first", 1, 2, HideoutPhase.Resolved), "raid", "first", 1));
        Assert.True(ledger.TryAccept(HideoutMissionRuntimeTests.State("second", 2, 1, HideoutPhase.BossBattle, 12), "raid", "second", 2));
        Assert.False(ledger.TryAccept(HideoutMissionRuntimeTests.State("first", 1, 100, HideoutPhase.Resolved), "raid", "second", 2));
        Assert.Equal(new[] { 10, 11, 12 }, ledger.GetSpawnedSeeds());
        Assert.Equal(HideoutPhase.BossBattle, ledger.Latest.Phase);
    }
}
