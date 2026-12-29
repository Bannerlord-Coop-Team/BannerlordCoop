using Coop.Api.Messaging;
using Common.Util;
using HarmonyLib;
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
        ExerciseGrant(puppetSpawnedFirst, catchUpFirst, spawnedByHost, conflictingRefresh, conflictingRefreshFirst);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GrantAfterLeaderlessDeployment_ReturnsSoldierToAiAndRestoresCommand(bool puppetSpawnedFirst)
    {
        ExerciseGrant(puppetSpawnedFirst, afterDeployment: true);
    }

    private void ExerciseGrant(bool puppetSpawnedFirst, bool catchUpFirst = false, bool spawnedByHost = false,
        bool conflictingRefresh = false, bool conflictingRefreshFirst = false, bool afterDeployment = false)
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
                new[] { new TroopReserveEntry(1141, characterId, 0) }, isReceiverPlayerParty: true) }, 1, 1, 1000, 8);
            var enemySupplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker,
                returner.ObjectManager, new BattleAgentBudget());
            var spawnHandler = new CoopBattleMissionSpawnHandler(supplier, enemySupplier, returner.Resolve<IMessageBroker>(), BattleSideEnum.Defender);
            var controller = returner.Resolve<CoopBattleController>();
            Assert.True(controller.Session.TryBegin(battleId));
            returner.Resolve<IBattleHostRegistry>().Set(battleId,
                new BattleHostAssignment("holder", new[] { "returner" }, 1));
            typeof(Mission).GetField("<MissionBehaviors>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(mission.Shell, new List<MissionBehavior> { controller, spawnHandler, mission.DeploymentController });
            var spawner = (IPuppetSpawner)typeof(CoopBattleController)
                .GetField("puppetSpawner", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller);
            var previous = new BattleAgentSpawnData(Guid.NewGuid(), characterId, default, BattleSideEnum.Defender,
                22, "holder", eventPartyId, 1141, new Equipment(), default, null, movementId: 7,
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
            var broker = returner.Resolve<IMessageBroker>();
            if (puppetSpawnedFirst)
            {
                var puppet = mission.SpawnAgent(new AgentBuildData(hero.CharacterObject)
                    .Controller(AgentControllerType.None).Team(mission.DefenderTeam.Shell).Equipment(new Equipment()));
                puppet.Health = previous.Health;
                Assert.True(returner.Resolve<INetworkAgentRegistry>().TryRegisterAgent(
                    "holder", "returner", "returner:old", previous.AgentId, 7, puppet, 1));
                Assert.Single(mission.Agents);
            }
            else if (catchUpFirst)
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { previous }));
            if (!puppetSpawnedFirst) Assert.Empty(mission.Agents);
            Assert.Null(Mission.Current.InitialPlayerAgent);
            if (afterDeployment)
            {
                NpcReleaseMockPatches.Apply();
                mission.DeploymentInProgress = false;
                var team = mission.DefenderTeam.Shell;
                team.IsPlayerGeneral = true;
                team._orderControllers = new List<OrderController>
                {
                    ObjectHelper.SkipConstructor<OrderController>(), ObjectHelper.SkipConstructor<OrderController>(),
                };
                var infantry = mission.DefenderTeam.GetFormation(FormationClass.Infantry).Shell;
                var archers = mission.DefenderTeam.GetFormation(FormationClass.Ranged).Shell;
                team.FormationsIncludingEmpty = mission.DefenderTeam.Formations;
                Assert.True(controller.Deployment.OnLocalDeploymentFinished());

                var troop = returner.CreateRegisteredObject<CharacterObject>("spectated_troop");
                var soldier = mission.SpawnAgent(new AgentBuildData(troop).Team(team).Controller(AgentControllerType.AI));
                soldier.Formation = infantry;
                soldier.Controller = AgentControllerType.Player;
                mission.MainAgent = soldier;

                broker.Publish(this, grant);
                spawner.DrainPendingPuppets();

                Assert.Equal(2, mission.Agents.Count);
                Assert.Equal(AgentControllerType.AI, soldier.Controller);
                Assert.Same(hero.CharacterObject, mission.MainAgent.Character);
                Assert.Same(mission.MainAgent, mission.Shell.InitialPlayerAgent);
                Assert.Equal(AgentControllerType.Player, mission.MainAgent.Controller);
                Assert.Same(mission.MainAgent, team.PlayerOrderController.Owner);
                Assert.Same(mission.MainAgent, infantry.PlayerOwner);
                Assert.Same(mission.MainAgent, archers.PlayerOwner);
                return;
            }

            var refresh = new BattleAgentSpawnData(previous.AgentId, characterId, default, BattleSideEnum.Defender,
                17, "successor", eventPartyId, 1141, new Equipment(), default, null, movementId: 7,
                originalOwnerControllerId: "returner", movementScopeId: "returner:old", authorityRevision: 2);
            if (conflictingRefreshFirst)
                broker.Publish(this, new NetworkSpawnBattleAgents(new[] { refresh }));
            broker.Publish(this, grant);
            broker.Publish(this, new NetworkBattleHostAssigned(battleId, "successor", new[] { "returner" }, 2));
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
            Assert.True(returner.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(previous.AgentId, out var info));
            Assert.Equal("returner", info.CurrentAuthority);
            Assert.Equal(spawnedByHost ? 1 : 2, info.AuthorityRevision);
            Assert.Equal(previous.OriginalOwnerControllerId, info.OriginalOwner);
            Assert.Equal(previous.MovementScopeId, info.MovementScopeId);
            Assert.Equal(22, info.Agent.Health);
            Assert.Equal(0, supplier.GetRemainingForParty(eventPartyId));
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
}
