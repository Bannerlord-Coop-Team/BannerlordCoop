using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
internal class TutorDismissalCleanupPatch
{
    private static void Prefix(IssueBase __instance)
    {
        if (ModInformation.IsClient || __instance is not Issue issue || issue.IssueQuest is not Quest quest) return;
        // Without a start log, the pupil was never handed over and there is no focus to remove.
        if (!quest.IsOngoing || quest._startQuestLog == null) return;
        if (ContainerProvider.TryResolve<ILordsNeedsTutorService>(out var tutor)) tutor.FinalizeDismissedQuest(issue, quest);
    }
}
