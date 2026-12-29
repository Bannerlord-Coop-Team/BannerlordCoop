using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using System.Linq;
using TaleWorlds.Core;
using Behavior = SandBox.Issues.RivalGangMovingInIssueBehavior;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Patches;

/// <summary>Keep the local combat mission out of the field battle result and encounter cleanup paths.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal static class RivalGangEncounterPatches
{
    [HarmonyPatch(typeof(CombatMissionWithDialogueController), nameof(CombatMissionWithDialogueController.OnMissionTick))]
    [HarmonyPrefix]
    private static bool Tick(CombatMissionWithDialogueController __instance) =>
        !ContainerProvider.TryResolve<IRivalGangMission>(out var session) || !session.EndIfCancelled(__instance.Mission);

    [HarmonyPatch(typeof(CombatMissionWithDialogueController), nameof(CombatMissionWithDialogueController.IsSideDepleted))]
    [HarmonyPrefix]
    private static bool Depleted(CombatMissionWithDialogueController __instance, BattleSideEnum side, ref bool __result)
    {
        var mission = __instance.Mission;
        if (!ContainerProvider.TryResolve<IRivalGangMission>(out var session) || !session.OwnsMission(mission))
            return true;

        // There are no reinforcements. Vanilla counts the whole healthy campaign party when switching sides.
        __result = __instance._isMissionInitialized &&
            !mission.Teams.Any(team => team.Side == side && team.ActiveAgents.Any(agent => agent.IsHuman && agent.IsActive()));
        return false;
    }

    [HarmonyPatch(typeof(CampaignMissionComponent), nameof(CampaignMissionComponent.OnMissionResultReady))]
    [HarmonyPrefix]
    private static bool Result(CampaignMissionComponent __instance, MissionResult missionResult)
    {
        return !ContainerProvider.TryResolve<IRivalGangMission>(out var session) ||
            !session.RecordResult(__instance.Mission, missionResult);
    }

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.rival_gang_quest_after_fight_init))]
    [HarmonyPrefix]
    private static bool AfterFight()
    {
        if (ContainerProvider.TryResolve<IRivalGangMission>(out var session)) session.AfterFight();
        return false;
    }

    // A player joining mid-fight loads the rival party from the campaign snapshot instead of the creation commit.
    [HarmonyPatch(typeof(Quest), nameof(Quest.InitializeQuestOnGameLoad))]
    [HarmonyPostfix]
    private static void Loaded(Quest __instance)
    {
        var battle = __instance._rivalGangLeaderParty?.MapEvent;
        if (battle != null && ContainerProvider.TryResolve<IScriptedBattleTracker>(out var tracker))
            tracker.Mark(battle);
    }
}
