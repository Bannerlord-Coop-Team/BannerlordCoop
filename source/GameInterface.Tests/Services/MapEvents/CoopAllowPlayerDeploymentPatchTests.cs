using System;
using System.Collections.Generic;
using Common.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using Moq;
using SandBox.GameComponents;
using SandBox.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

[Collection(nameof(MissionCurrentCollection))]
public class CoopAllowPlayerDeploymentPatchTests
{
    [Fact]
    public void FieldBattleAllowsCameraFramingBeforeSpawnButSkipsLeaderlessDeploymentAfterSpawn()
    {
        RunInDeployment(Mission.MissionTeamAITypeEnum.FieldBattle, BattleSideEnum.Attacker, model =>
        {
            // MissionScreen asks on the first plan, before either side has spawned.
            Assert.True(model.CanPlayerSideDeployWithOrderOfBattle());

            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Defender);
            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Attacker);
            Assert.False(model.CanPlayerSideDeployWithOrderOfBattle());
        }, heroOnField: false);
    }

    [Fact]
    public void SallyOutDefenderFinishesDeploymentWithoutTheOrderOfBattleItNeverOpened()
    {
        RunInDeployment(Mission.MissionTeamAITypeEnum.SallyOut, BattleSideEnum.Defender, model =>
        {
            Assert.False(model.CanPlayerSideDeployWithOrderOfBattle());
            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Attacker);
            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Defender);

            // Native deployment never deploys a sally-out defender's formations, so its Order of Battle is never
            // initialized. Deployment finish hands it the gate exactly as MissionGauntletOrderOfBattleUIHandler does.
            var orderOfBattle = ObjectHelper.SkipConstructor<SPOrderOfBattleVM>();
            AccessTools.Field(typeof(OrderOfBattleVM), "_allFormations")
                .SetValue(orderOfBattle, new List<OrderOfBattleFormationItemVM>());

            orderOfBattle.OnDeploymentFinalized(model.CanPlayerSideDeployWithOrderOfBattle());
        });
    }

    [Fact]
    public void SallyOutAttackerKeepsItsOwnOrderOfBattle()
    {
        RunInDeployment(Mission.MissionTeamAITypeEnum.SallyOut, BattleSideEnum.Attacker, model =>
        {
            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Defender);
            Mission.Current.OnBattleSideSpawned(BattleSideEnum.Attacker);
            Assert.True(model.CanPlayerSideDeployWithOrderOfBattle());
        });
    }

    private static void RunInDeployment(Mission.MissionTeamAITypeEnum missionType, BattleSideEnum playerSide,
        Action<SandboxBattleInitializationModel> act, bool heroOnField = true)
    {
        var harmony = new Harmony("tests.coop-allow-player-deployment");
        var previousMission = Mission._current;
        var modelsField = AccessTools.Field(typeof(MissionGameModels), "<Current>k__BackingField");
        var previousModels = modelsField.GetValue(null);
        try
        {
            var mission = ObjectHelper.SkipConstructor<Mission>();
            AccessTools.Field(typeof(Mission), "<MissionTeamAIType>k__BackingField")
                .SetValue(mission, missionType);
            mission._missionMode = MissionMode.Deployment;
            mission._spawnedBattleSides = new bool[2];
            mission.Teams = new Mission.TeamCollection(mission);
            var playerTeam = ObjectHelper.SkipConstructor<Team>();
            AccessTools.Field(typeof(Team), "<Side>k__BackingField").SetValue(playerTeam, playerSide);
            mission.Teams._playerTeam = playerTeam;
            Mission._current = mission;
            BattleSpawnGate.BeginBattle("player-deployment");

            // Simulate a small party's false native answer without loading a campaign.
            var model = missionType == Mission.MissionTeamAITypeEnum.FieldBattle
                ? new Mock<SandboxBattleInitializationModel>().Object
                : new SandboxBattleInitializationModel();
            var models = ObjectHelper.SkipConstructor<MissionGameModels>();
            AccessTools.Field(typeof(MissionGameModels), "<BattleInitializationModel>k__BackingField").SetValue(models, model);
            modelsField.SetValue(null, models);

            Assert.NotEmpty(harmony.CreateClassProcessor(typeof(CoopAllowPlayerDeploymentPatch)).Patch());
            // The real lookup needs a live campaign and native agents.
            harmony.Patch(AccessTools.Method(typeof(CoopAllowPlayerDeploymentPatch), "LocalPlayerHeroOnField"),
                prefix: new HarmonyMethod(typeof(CoopAllowPlayerDeploymentPatchTests),
                    heroOnField ? nameof(HeroOnField) : nameof(HeroAbsent)));

            act(model);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            BattleSpawnGate.EndBattle();
            modelsField.SetValue(null, previousModels);
            Mission._current = previousMission;
        }
    }

    private static bool HeroAbsent() => false;

    private static bool HeroOnField(ref bool __result)
    {
        __result = true;
        return false;
    }
}
