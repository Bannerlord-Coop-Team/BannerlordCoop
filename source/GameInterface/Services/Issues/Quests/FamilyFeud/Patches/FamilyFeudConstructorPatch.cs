using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>The owner constructs the dialogue with an existing hero. Occupation already replicates from the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), MethodType.Constructor, new[] { typeof(string), typeof(Hero), typeof(CampaignTime),
    typeof(Settlement), typeof(Hero), typeof(int) })]
internal class FamilyFeudConstructorPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var setOccupation = AccessTools.Method(typeof(Hero), nameof(Hero.SetNewOccupation));
        var replacement = AccessTools.Method(typeof(FamilyFeudConstructorPatch), nameof(SetOccupation));
        var count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(setOccupation))
            {
                count++;
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException($"Expected one culprit occupation change, found {count}");
    }

    private static void SetOccupation(Hero culprit, Occupation occupation)
    {
        if (ModInformation.IsServer) culprit.SetNewOccupation(occupation);
    }
}
