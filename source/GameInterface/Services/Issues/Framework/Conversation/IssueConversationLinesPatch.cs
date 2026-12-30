using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Conversation;

/// <summary>Keep the open dialogue pointing at the same lines when a quest or issue removes its sentences.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(ConversationManager), nameof(ConversationManager.RemoveRelatedLines))]
internal static class IssueConversationLinesPatch
{
    [HarmonyPrefix]
    private static void Prefix(ConversationManager __instance, object o)
    {
        if (!__instance.IsConversationInProgress || o is not (QuestBase or QuestTaskBase or IssueBase)) return;

        int RemovedBefore(int index) => __instance._sentences.Take(index).Count(line => line.RelatedObject == o);

        __instance._currentSentence -= RemovedBefore(__instance._currentSentence);
        var options = __instance.CurOptions;
        if (options == null) return;

        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            option.SentenceNo -= RemovedBefore(option.SentenceNo);
            options[i] = option;
        }
    }
}
