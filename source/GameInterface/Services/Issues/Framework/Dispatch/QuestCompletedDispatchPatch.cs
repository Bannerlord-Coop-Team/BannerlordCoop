using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Retains vanilla's last completion detail until the quest's outer completion call returns.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnQuestCompleted))]
internal class QuestCompletedDispatchPatch
{
    [HarmonyPrefix]
    private static void Prefix(QuestBase quest, out IssueBase __state)
    {
        __state = Campaign.Current?.IssueManager != null ? IssueManager.GetIssueOfQuest(quest) : null;
    }

    [HarmonyPostfix]
    private static void Postfix(QuestBase quest, QuestBase.QuestCompleteDetails detail)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.ObserveQuestCompletion(quest, detail);
    }

    // Only accept a throwing dispatch's detail if this dispatch itself removed the issue from IssueManager,
    // so an outer throwing dispatch cannot overwrite a completed inner ending's detail.
    [HarmonyFinalizer]
    private static void Finalizer(QuestBase quest, QuestBase.QuestCompleteDetails detail, IssueBase __state, Exception __exception)
    {
        if (__exception == null || __state == null) return;

        var issues = Campaign.Current?.IssueManager?.Issues;
        if (issues != null && __state.IssueOwner != null &&
            issues.TryGetValue(__state.IssueOwner, out var current) && ReferenceEquals(current, __state))
            return;

        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.ObserveQuestCompletion(quest, detail);
    }
}
