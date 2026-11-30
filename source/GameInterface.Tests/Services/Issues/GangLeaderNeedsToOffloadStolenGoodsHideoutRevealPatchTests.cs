using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;
using HarmonyLib;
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
        var ownerHelper = AccessTools.DeclaredMethod(typeof(GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch),
            nameof(GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch.SetVisibleOnOwner));
        var setter = AccessTools.PropertySetter(typeof(Settlement), nameof(Settlement.IsVisible));

        var patched = GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch.Transpiler(original).ToList();

        Assert.Single(patched, instruction => instruction.Calls(ownerHelper));
        Assert.DoesNotContain(patched, instruction => instruction.Calls(setter));
    }
}
