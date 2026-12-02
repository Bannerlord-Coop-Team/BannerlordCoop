using Common;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.EscortMerchantCaravanIssueBehavior.EscortMerchantCaravanIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.EscortMerchantCaravanIssueBehavior.EscortMerchantCaravanIssueQuest;

namespace GameInterface.Services.Issues.Quests.EscortMerchantCaravan.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.ChangeIssueOwner))]
internal class EscortGiverChangePatch
{
    private static bool Prefix(IssueBase issue, Hero newOwner)
    {
        if (!(issue is Issue)) return true;
        if (ModInformation.IsClient) return CallOriginalPolicy.IsOriginalAllowed();
        var previous = issue.IssueOwner;
        if (issue.IssueQuest is Quest quest)
        {
            // Moving the issue first would hide the dead giver's quest from IssueManager.OnHeroKilled.
            if (previous.IsDead && quest.IsOngoing && ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) &&
                ContainerProvider.TryResolve<IIssueCancellationCoordinator>(out var cancellation))
            {
                var log = cancellation.BuildGiverDeathLog(issue);
                dispatcher.RunAsOwners<Quest>(current =>
                {
                    if (current == quest) current.CompleteQuestWithCancel(log);
                });
            }
            return false;
        }
        return newOwner != null && newOwner != previous && newOwner.Issue == null;
    }
}
