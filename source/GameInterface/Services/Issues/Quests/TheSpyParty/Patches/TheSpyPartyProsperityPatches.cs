using GameInterface.Services.Issues.Framework;
using GameInterface.Services.Towns;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>Route both success paths through the town's synced prosperity writer.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyProsperityPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.PlayerFoundTheSpyAndKilledHim));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.AlternativeSolutionEndWithSuccessConsequence));
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.PropertySetter(typeof(Town), nameof(Town.Prosperity)),
            AccessTools.Method(typeof(TownProsperity), nameof(TownProsperity.SetProsperity)));
}
