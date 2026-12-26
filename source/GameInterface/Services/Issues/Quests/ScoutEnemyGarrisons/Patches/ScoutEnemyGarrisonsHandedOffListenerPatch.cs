using Common;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.ScoutEnemyGarrisonsIssueBehavior.ScoutEnemyGarrisonsQuest;

namespace GameInterface.Services.Issues.Quests.ScoutEnemyGarrisons.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ScoutEnemyGarrisonsHandedOffListenerPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.HourlyTick));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnSettlementOwnerChanged));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
    }

    // Only the hourly tick repeats after a clock correction. Ownership and kingdom changes don't.
    [HarmonyPrefix]
    internal static bool Prefix(Quest __instance, MethodBase __originalMethod) =>
        !ScoutEnemyGarrisonsBranchPatches.IsHandedOff(__instance) &&
        (ModInformation.IsServer || __originalMethod.Name != nameof(Quest.HourlyTick) || !__instance.QuestDueTime.IsPast);
}
