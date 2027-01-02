using Common;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Captures the journal and finishes running server quests before vanilla detaches them.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
internal class IssueFinalizedJournalPatch
{
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    private static void Prefix(IssueBase __instance)
    {
        if (ModInformation.IsClient || !ContainerProvider.TryResolve<IQuestTypeRegistry>(out var registry) ||
            !registry.TryGet(__instance.GetType(), out var descriptor)) return;

        MessageBroker.Instance.Publish(__instance, new IssueJournalObserved(__instance));

        // Old saves can contain started quests. Other mirrors may need their own owner-specific cleanup.
        var quest = __instance.IssueQuest;
        if (quest?.IsOngoing != true) return;
        if (descriptor is not IFinalizeQuestOnIssueEndDescriptor && !Campaign.Current.QuestManager.Quests.Contains(quest))
        {
            // Some constructors track the giver or a settlement before the quest starts.
            quest.RemoveAllTrackedObjects();
            return;
        }

        // CompleteQuestWithCancel would dispatch OnQuestCompleted and end the issue a second time.
        quest.FinalizeQuest();
        quest.AfterFinalize();
    }
}
