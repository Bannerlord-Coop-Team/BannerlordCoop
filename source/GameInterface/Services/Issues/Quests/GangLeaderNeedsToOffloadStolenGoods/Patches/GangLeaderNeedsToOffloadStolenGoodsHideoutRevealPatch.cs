using Common;
using Common.Util;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

// The hideout's spotted state is server managed, the owner's client reveals its quest hideout for itself.
// Only the setter runs under AllowedThread so StartQuest in the same accept still publishes QuestAcceptanceStarted.
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
internal class GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var setter = AccessTools.PropertySetter(typeof(Settlement), nameof(Settlement.IsVisible));
        var replacement = AccessTools.Method(
            typeof(GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch), nameof(SetVisibleOnOwner));
        var replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(setter))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1) throw new InvalidOperationException("The stolen goods quest accept no longer sets Settlement.IsVisible once");
    }

    private static void SetVisibleOnOwner(Settlement hideout, bool visible)
    {
        using (ModInformation.IsClient ? new AllowedThread() : null)
        {
            hideout.IsVisible = visible;
        }
    }
}
