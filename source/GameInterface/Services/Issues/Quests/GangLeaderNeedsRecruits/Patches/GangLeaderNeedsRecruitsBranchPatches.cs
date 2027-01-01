using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits.Patches;

/// <summary>Hands the gang leader's payment to the server, which pays from its own recruit count.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderNeedsRecruitsBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.ApplyQuestSuccessConsequences))]
    [HarmonyPrefix]
    private static bool PaidPrefix(Quest __instance)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
        {
            return true;
        }

        return dispatcher.BeforeQuestBranch(__instance, (byte)GangLeaderNeedsRecruitsBranch.Paid);
    }
}
