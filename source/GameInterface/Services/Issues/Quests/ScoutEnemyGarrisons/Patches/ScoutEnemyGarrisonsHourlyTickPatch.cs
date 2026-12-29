using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.ScoutEnemyGarrisonsIssueBehavior.ScoutEnemyGarrisonsQuest;

namespace GameInterface.Services.Issues.Quests.ScoutEnemyGarrisons.Patches;

/// <summary>
/// The owner's clock can pass the deadline first. Pause scouting until the server ends the quest or the clock is corrected.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.HourlyTick))]
internal class ScoutEnemyGarrisonsHourlyTickPatch
{
    // With all targets neutral, each tick would log and request cancellation again until the server replies.
    [HarmonyPrefix]
    private static bool Prefix(Quest __instance) =>
        !ScoutEnemyGarrisonsBranchPatches.IsHandedOff(__instance) && !__instance.QuestDueTime.IsPast;
}
