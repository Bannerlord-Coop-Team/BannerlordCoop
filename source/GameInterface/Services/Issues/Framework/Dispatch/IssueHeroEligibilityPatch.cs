using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Asks the server's unstarted quests whether a hero can offer an issue.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanHaveCampaignIssuesInfoIsRequested))]
internal class IssueHeroEligibilityPatch
{
    [HarmonyPostfix]
    private static void Postfix(IssueBase __instance, Hero hero, ref bool result)
    {
        if (ModInformation.IsClient || !result) return;

        // IssueManager visits every issue, but QuestManager only asks quests that ran StartQuest.
        var quest = __instance.IssueQuest;
        if (quest != null && quest.IsOngoing && !Campaign.Current.QuestManager.Quests.Contains(quest))
            quest.OnHeroCanHaveCampaignIssuesInfoIsRequested(hero, ref result);
    }
}
