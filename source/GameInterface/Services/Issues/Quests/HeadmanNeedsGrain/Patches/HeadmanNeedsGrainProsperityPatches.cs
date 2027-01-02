using GameInterface.Services.Issues.Framework;
using GameInterface.Services.Towns;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = TaleWorlds.CampaignSystem.Issues.HeadmanNeedsGrainIssueBehavior.HeadmanNeedsGrainIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.HeadmanNeedsGrainIssueBehavior.HeadmanNeedsGrainIssueQuest;

namespace GameInterface.Services.Issues.Quests.HeadmanNeedsGrain.Patches;

[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
public class HeadmanNeedsGrainProsperityPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.Success));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.TimeoutFail));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.AlternativeSolutionEndWithSuccessConsequence));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.AlternativeSolutionEndWithFailureConsequence));
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.PropertySetter(typeof(Town), nameof(Town.Prosperity)),
            AccessTools.Method(typeof(TownProsperity), nameof(TownProsperity.SetProsperity)));
}
