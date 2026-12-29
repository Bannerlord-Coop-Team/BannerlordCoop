using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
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

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var setter = AccessTools.PropertySetter(typeof(Town), nameof(Town.Prosperity));
        var replacement = AccessTools.Method(typeof(FamilyFeudProsperityPatches), nameof(SetProsperity));
        var count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(setter))
            {
                count++;
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException($"Expected one prosperity change, found {count}");
    }

    public static void SetProsperity(Town town, float value) => town._prosperity = Math.Max(0f, value);
}
