using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks the hideout reveal call in the vanilla stolen goods quest accept method.</summary>
public class GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatchTests
{
    [Fact]
    public void Transpiler_QuestAcceptedConsequences_RevealsHideoutThroughOwnerHelper()
    {
        var accept = AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.QuestAcceptedConsequences));
        var original = PatchProcessor.GetOriginalInstructions(accept);
        var patch = typeof(GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch);
        var transpiler = AccessTools.MethodDelegate<Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>>>(
            AccessTools.DeclaredMethod(patch, "Transpiler"));
        var ownerHelper = AccessTools.DeclaredMethod(patch, "SetVisibleOnOwner");
        var setter = AccessTools.PropertySetter(typeof(Settlement), nameof(Settlement.IsVisible));

        var patched = transpiler(original).ToList();

        Assert.Single(patched, instruction => instruction.Calls(ownerHelper));
        Assert.DoesNotContain(patched, instruction => instruction.Calls(setter));
    }
}
