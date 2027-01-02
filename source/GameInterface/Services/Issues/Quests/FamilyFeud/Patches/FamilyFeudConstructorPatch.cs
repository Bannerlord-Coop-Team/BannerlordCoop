using Common;
using GameInterface.Services.Issues.Framework;
using HarmonyLib;
using System.Collections.Generic;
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
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.Method(typeof(Hero), nameof(Hero.SetNewOccupation)),
            AccessTools.Method(typeof(FamilyFeudConstructorPatch), nameof(SetOccupation)));

    private static void SetOccupation(Hero culprit, Occupation occupation)
    {
        if (ModInformation.IsServer) culprit.SetNewOccupation(occupation);
    }
}
