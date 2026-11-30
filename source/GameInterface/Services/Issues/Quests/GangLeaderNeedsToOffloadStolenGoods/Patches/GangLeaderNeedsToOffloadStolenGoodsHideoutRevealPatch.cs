using Common;
using Common.Util;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

/// <summary>Lets the owning client reveal its quest hideout without suppressing the StartQuest notification.</summary>
internal sealed class GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch : IAutoSync
{
    public GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch(IAutoSyncPatchCollector collector, IQuestFeatureFlag questFeatureFlag)
    {
        if (!questFeatureFlag.IsEnabled) return;

        // Compile the accept after AutoSync patches the visibility setter.
        collector.AddTranspiler(
            AccessTools.Method(typeof(Quest), nameof(Quest.QuestAcceptedConsequences)),
            AccessTools.Method(typeof(GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch), nameof(Transpiler)));
    }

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
