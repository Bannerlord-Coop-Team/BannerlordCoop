using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Retains vanilla's last completion detail until the quest's outer completion call returns.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnQuestCompleted))]
internal class QuestCompletedDispatchPatch
{
    // Record before listeners run so a late cleanup throw after IssueManager removes the issue still announces it.
    [HarmonyPrefix]
    private static void Prefix(QuestBase quest, QuestBase.QuestCompleteDetails detail)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.ObserveQuestCompletion(quest, detail);
    }
}
