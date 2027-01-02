using GameInterface.Services.Issues.Framework;
using GameInterface.Services.Towns;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>TownSync tracks the field. Send the clamped value even when a native caller inlines the setter.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
public class FamilyFeudProsperityPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.TiemoutFailConsequences));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.AlternativeSolutionEndWithFailureConsequence));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.LordSolutionConsequenceWithAcceptCounterOffer));
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.PropertySetter(typeof(Town), nameof(Town.Prosperity)),
            AccessTools.Method(typeof(TownProsperity), nameof(TownProsperity.SetProsperity)));
}
