using Coop.Api.Messaging;
using Common.Util;
using HarmonyLib;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Missions;
using Missions.Battles;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public class RetainedPlayerHeroBootstrapTests : MissionTestEnvironment
{
    public RetainedPlayerHeroBootstrapTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, true, false, false, false)]
    [InlineData(false, true, false, false, false)]
    public void AcceptedGrantAttachesInitialPlayerBeforeSetupEvenWhenSpawnOrderingChanges(
        bool catchUpFirst, bool spawnedByHost, bool puppetSpawnedFirst,
        bool conflictingRefresh, bool conflictingRefreshFirst)
    {
        WithGrant(spawnedByHost, puppetSpawnedFirst, scenario =>
        {
            var mission = scenario.Mission;
            var controller = scenario.Controller;
            var spawnHandler = scenario.SpawnHandler;
            var supplier = scenario.Supplier;
            var broker = scenario.Broker;
            var spawner = scenario.Spawner;
            var grant = scenario.Grant;
            var previous = grant.Previous;
            if (catchUpFirst)
            {
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { previous }));
                Assert.Empty(mission.Agents);
                Assert.Null(Mission.Current.InitialPlayerAgent);
            }

            var refresh = new BattleAgentSpawnData(previous.AgentId, previous.CharacterId, default, BattleSideEnum.Defender,
                17, "successor", previous.MapEventPartyId, 1141, new Equipment(), default, null, movementId: 7,
                originalOwnerControllerId: "returner", movementScopeId: "returner:old", authorityRevision: 2);
            if (conflictingRefreshFirst)
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { refresh }));
            broker.Publish(this, grant);
            broker.Publish(this, new NetworkBattleHostAssigned(grant.BattleInstanceId, "successor", new[] { "returner" }, 2));
            if (conflictingRefresh)
            {
                mission.DeploymentController.TeamSetupOver = true;
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { refresh }));
                Common.GameThread.Instance.Update(TimeSpan.Zero);
            }
            else if (!catchUpFirst && !puppetSpawnedFirst)
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { previous }));
            spawner.DrainPendingPuppets();
            Assert.Single(mission.Agents);
            Assert.Equal(puppetSpawnedFirst ? 0 : 1, mission.InitialPlayerBuildCount);
            Assert.Same(Mission.Current.InitialPlayerAgent, Mission.Current.MainAgent);
            Assert.True(controller.HasRetainedPlayerAgent(Mission.Current.InitialPlayerAgent));
            Assert.False(spawnHandler.IsSized);
            Assert.Equal(conflictingRefresh, mission.DeploymentController.TeamSetupOver);
            Assert.False(controller.Deployment.IsCommitted);
            Assert.Equal(AgentControllerType.None, Mission.Current.InitialPlayerAgent.Controller);
            Assert.True(Mission.Current.InitialPlayerAgent.IsPaused);
            Assert.True(scenario.Returner.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(previous.AgentId, out var info));
            Assert.Equal("returner", info.CurrentAuthority);
            Assert.Equal(spawnedByHost ? 1 : 2, info.AuthorityRevision);
            Assert.Equal(previous.OriginalOwnerControllerId, info.OriginalOwner);
            Assert.Equal(previous.MovementScopeId, info.MovementScopeId);
            Assert.Equal(22, info.Agent.Health);
            Assert.Equal(0, supplier.GetRemainingForParty(previous.MapEventPartyId));
            Assert.Equal(1, supplier.CaptureAllocationSnapshot().SuppliedTroops);
            // Exercise the actual post-Init clamp; native scene/plan initialization is outside this fixture.
            var spawnLogic = ObjectHelper.SkipConstructor<DefaultBattleMissionAgentSpawnLogic>();
            var phase = new MissionSpawnPhase { TotalSpawnNumber = 1, InitialSpawnNumber = 1 };
            AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_phases").SetValue(spawnLogic,
                new[] { new List<MissionSpawnPhase> { phase }, new List<MissionSpawnPhase>() });
            AccessTools.Field(typeof(CoopBattleMissionSpawnHandler), "_missionAgentSpawnLogic").SetValue(spawnHandler, spawnLogic);
            spawnHandler.ClampPhasesToOwnedShare(BattleSideEnum.Defender, supplier.CaptureAllocationSnapshot());
            Assert.Equal(0, phase.InitialSpawnNumber);
            Assert.Equal(0, phase.TotalSpawnNumber);
            Assert.Equal(0, phase.RemainingSpawnNumber);
            Assert.Empty(supplier.SupplyTroops(phase.InitialSpawnNumber));
            Assert.False(spawnHandler.IsSized);
            Assert.Equal(conflictingRefresh, mission.DeploymentController.TeamSetupOver);
            Assert.False(controller.Deployment.IsCommitted);
            Assert.Equal("returner", info.CurrentAuthority);
            Assert.Equal(spawnedByHost ? 1 : 2, info.AuthorityRevision);
            Assert.Equal(previous.OriginalOwnerControllerId, info.OriginalOwner);
            Assert.Equal(previous.MovementScopeId, info.MovementScopeId);
            Assert.Equal(1, supplier.CaptureAllocationSnapshot().SuppliedTroops);

            broker.Publish(this, grant);
            broker.Publish(this, new NetworkSpawnBattleAgents(new[] { previous }));
            spawner.DrainPendingPuppets();
            Assert.Single(mission.Agents);
            Assert.Equal(puppetSpawnedFirst ? 0 : 1, mission.InitialPlayerBuildCount);
        });
    }

    [Fact]
    public void RetainedHero_WithAnOutsideReserve_StaysPendingUntilPeersReplay()
    {
        WithGrant(spawnedByHost: false, puppetSpawnedFirst: false, scenario =>
        {
            var relief = Mission.Current.GetMissionBehavior<SiegeReliefDeployment>();
            Assert.True(relief.EnterOutside);
            Assert.False(scenario.Controller.SiegeDeployment.HasReplays);

            // The grant and the old holder's spawn arrive before its end-of-replay marker.
            scenario.Broker.Publish(this, scenario.Grant);
            scenario.Broker.Publish(this, new NetworkSpawnBattleAgents(new[] { scenario.Grant.Previous }));
            scenario.Spawner.DrainPendingPuppets();

            Assert.Empty(scenario.Mission.Agents);
            var pending = Assert.Single(scenario.Spawner.GetPendingPuppets());
            Assert.Equal(scenario.Grant.Previous.AgentId, pending.Spawn.AgentId);
            Assert.Equal("returner", pending.Spawn.OwnerControllerId);
            Assert.Equal(SiegeEntryResult.Waiting, scenario.Controller.SiegeDeployment.TryEnter(relief, deadlinePassed: false));
            Assert.Equal(SiegeEntryResult.ReplayTimeout, scenario.Controller.SiegeDeployment.TryEnter(relief, deadlinePassed: true));
        }, deployOutside: true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GrantAfterLeaderlessDeployment_ReturnsSoldierToAiAndRestoresCommand(
        bool puppetSpawnedFirst, bool isSergeant)
    {
        WithGrant(spawnedByHost: false, puppetSpawnedFirst, scenario =>
        {
            var mission = scenario.Mission;
            NpcReleaseMockPatches.Apply();
            mission.DeploymentInProgress = false;
            var team = mission.DefenderTeam.Shell;
            team.IsPlayerGeneral = !isSergeant;
            team.IsPlayerSergeant = isSergeant;
            team._orderControllers = new List<OrderController>
            {
                ObjectHelper.SkipConstructor<OrderController>(), ObjectHelper.SkipConstructor<OrderController>(),
            };
            var infantry = mission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
            var archers = mission.DefenderTeam.GetFormation(FormationClass.Ranged).Shell;
            team.FormationsIncludingEmpty = mission.DefenderTeam.Formations;
            Assert.True(scenario.Controller.Deployment.OnLocalDeploymentFinished());

            var troop = scenario.Returner.CreateRegisteredObject<CharacterObject>("spectated_troop");
            var soldier = mission.SpawnAgent(new AgentBuildData(troop).Team(team).Controller(AgentControllerType.AI));
            soldier.Formation = infantry;
            soldier.Controller = AgentControllerType.Player;
            mission.MainAgent = soldier;

            scenario.Broker.Publish(this, scenario.Grant);
            scenario.Spawner.DrainPendingPuppets();

            Assert.Equal(2, mission.Agents.Count);
            Assert.Equal(AgentControllerType.AI, soldier.Controller);
            Assert.Same(scenario.Hero.CharacterObject, mission.MainAgent.Character);
            Assert.Same(mission.MainAgent, mission.Shell.InitialPlayerAgent);
            Assert.Equal(AgentControllerType.Player, mission.MainAgent.Controller);
            Assert.False(mission.MainAgent.IsPaused);
            Assert.Same(infantry, mission.MainAgent.Formation);
            Assert.Same(mission.MainAgent, team.PlayerOrderController.Owner);
            Assert.Same(mission.MainAgent, infantry.PlayerOwner);
            if (isSergeant)
                Assert.NotSame(mission.MainAgent, archers.PlayerOwner);
            else
                Assert.Same(mission.MainAgent, archers.PlayerOwner);
        });
    }

    /// <summary>A returning player with a supplied hero and a pending handoff from the holder.</summary>
    private sealed record GrantScenario(EnvironmentInstance Returner, MockMission Mission, CoopBattleController Controller,
        CoopBattleMissionSpawnHandler SpawnHandler, CoopTroopSupplier Supplier, IPuppetSpawner Spawner,
        IMessageBroker Broker, NetworkRetainedPlayerHero Grant, Hero Hero);

    private void WithGrant(bool spawnedByHost, bool puppetSpawnedFirst, Action<GrantScenario> verify,
        bool deployOutside = false)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds) = SetupCoopBattle("holder", "returner");
        var returner = Clients.Last();
        returner.Call(() =>
        {
            var mission = fixture.CreateMission(returner);
            mission.DeploymentInProgress = true;
            mission.TrackInitialPlayerAgent = true;
            mission.PlayerTeam = mission.DefenderTeam;
            mission.Shell.Teams = mission.Teams;
            mission.Teams._playerTeam = mission.PlayerTeam.Shell;
            var players = returner.Resolve<IPlayerManager>();
            Assert.True(players.TryGetPlayer("returner", out var player));
            Assert.True(returner.ObjectManager.TryGetObject<Hero>(player.HeroId, out var hero));
            Assert.True(returner.ObjectManager.TryGetId(hero.CharacterObject, out var characterId));
            players.RemovePlayer(player);
            Assert.True(players.AddPlayer(new Player("returner", player.HeroId, partyIds[1], player.ClanId, characterId)));
            Game.Current.PlayerTroop = hero.CharacterObject;
            Assert.Same(hero, Hero.MainHero);
            Assert.True(returner.ObjectManager.TryGetObject<MobileParty>(partyIds[1], out var party));
            var eventParty = party.MapEvent.DefenderSide.Parties.Single(value => value.Party == party.Party);
            Assert.True(returner.ObjectManager.TryGetId(eventParty, out var eventPartyId));
            var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Defender,
                returner.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve(eventPartyId, 1,
                new[] { new TroopReserveEntry(1141, characterId, 0) }, isReceiverPlayerParty: true,
                deployOutside: deployOutside) }, 1, 1, 1000, 8);
            var enemySupplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker,
                returner.ObjectManager, new BattleAgentBudget());
            var broker = returner.Resolve<IMessageBroker>();
            var spawnHandler = new CoopBattleMissionSpawnHandler(supplier, enemySupplier, broker, BattleSideEnum.Defender);
            var controller = returner.Resolve<CoopBattleController>();
            Assert.True(controller.Session.TryBegin(battleId));
            returner.Resolve<IBattleHostRegistry>().Set(battleId,
                new BattleHostAssignment("holder", new[] { "returner" }, 1));
            var behaviors = new List<MissionBehavior> { controller, spawnHandler, mission.DeploymentController };
            if (deployOutside)
                behaviors.Add(new SiegeReliefDeployment(supplier, enemySupplier, BattleSideEnum.Defender, isLateJoin: true,
                    controller.PendingAttackerPositions));
            typeof(Mission).GetField("<MissionBehaviors>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(mission.Shell, behaviors);
            var spawner = (IPuppetSpawner)typeof(CoopBattleController)
                .GetField("puppetSpawner", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller);
            var previous = new BattleAgentSpawnData(Guid.NewGuid(), characterId, default, BattleSideEnum.Defender,
                22, "holder", eventPartyId, 1141, new Equipment(), default, null,
                formationIndex: (int)FormationClass.Infantry, movementId: 7,
                originalOwnerControllerId: spawnedByHost ? "holder" : "returner",
                movementScopeId: spawnedByHost ? "holder:current" : "returner:old", authorityRevision: spawnedByHost ? 0 : 1);
            var grant = new NetworkRetainedPlayerHero(battleId, 1, "returner", previous);
            Assert.Same(controller, Mission.Current.GetMissionBehavior<CoopBattleController>());
            Assert.Same(spawnHandler, Mission.Current.GetMissionBehavior<CoopBattleMissionSpawnHandler>());
            Assert.Equal("returner", controller.Session.OwnControllerId);
            Assert.True(spawnHandler.HasSuppliedPlayerOrigin(previous));
            var migrator = (IBattleAuthorityMigrator)typeof(CoopBattleController)
                .GetField("authorityMigrator", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller);
            Assert.True(migrator.IsCurrentPlayerHandoff(grant));

            if (puppetSpawnedFirst)
            {
                var puppet = mission.SpawnAgent(new AgentBuildData(hero.CharacterObject)
                    .Controller(AgentControllerType.None).Team(mission.DefenderTeam.Shell).Equipment(new Equipment()));
                puppet.Health = previous.Health;
                puppet.Formation = mission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
                Assert.True(returner.Resolve<INetworkAgentRegistry>().TryRegisterAgent(
                    "holder", previous.OriginalOwnerControllerId, previous.MovementScopeId,
                    previous.AgentId, previous.MovementId, puppet, previous.AuthorityRevision));
                Assert.Single(mission.Agents);
            }
            else
            {
                Assert.Empty(mission.Agents);
            }
            Assert.Null(Mission.Current.InitialPlayerAgent);

            verify(new GrantScenario(returner, mission, controller, spawnHandler, supplier, spawner, broker, grant, hero));
        });
    }
}
