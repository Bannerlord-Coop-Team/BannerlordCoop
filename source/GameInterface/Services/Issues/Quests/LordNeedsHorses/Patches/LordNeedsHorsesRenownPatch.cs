using Common;
using GameInterface.Services.Issues.Framework;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Quest = TaleWorlds.CampaignSystem.Issues.LordNeedsHorsesIssueBehavior.LordNeedsHorsesIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordNeedsHorses.Patches;

/// <summary>The owner's success replay receives the server's renown and must not award it again.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnCompleteWithSuccess))]
internal class LordNeedsHorsesRenownPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        return IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.Apply)),
            AccessTools.Method(typeof(LordNeedsHorsesRenownPatch), nameof(ApplyRenownOnServer)));
    }

    private static void ApplyRenownOnServer(Hero hero, float renown, bool doNotNotify)
    {
        if (ModInformation.IsServer) GainRenownAction.Apply(hero, renown, doNotNotify);
    }
}
