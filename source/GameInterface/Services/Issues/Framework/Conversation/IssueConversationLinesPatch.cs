using HarmonyLib;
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

        // Work backwards so each comparison still uses the original position of the removed line.
        var options = __instance.CurOptions;
        for (var i = __instance._sentences.Count - 1; i >= 0; i--)
        {
            if (__instance._sentences[i].RelatedObject != o) continue;
            if (__instance._currentSentence > i) __instance._currentSentence--;
            if (options == null) continue;

            for (var j = 0; j < options.Count; j++)
            {
                var option = options[j];
                if (option.SentenceNo <= i) continue;
                option.SentenceNo--;
                options[j] = option;
            }
        }
    }
}
