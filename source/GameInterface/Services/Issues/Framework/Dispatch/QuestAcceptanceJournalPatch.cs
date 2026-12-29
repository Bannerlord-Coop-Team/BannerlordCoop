using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;

namespace GameInterface.Services.Issues.Framework.Dispatch;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class QuestAcceptanceJournalPatch
{
    [HarmonyPatch(typeof(QuestBase), nameof(QuestBase.StartQuest))]
    [HarmonyPrefix]
    private static void StartPrefix(QuestBase __instance)
    {
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed())
            MessageBroker.Instance.Publish(__instance, new QuestAcceptanceStarted(__instance));
    }

    [HarmonyPatch(typeof(ConversationSentence), nameof(ConversationSentence.RunConsequence))]
    [HarmonyPrefix]
    private static void BeginChoice(out IIssueConversationGuard __state)
    {
        __state = null;
        if (ModInformation.IsClient && Campaign.Current?.ConversationManager?.IsConversationInProgress == true &&
            ContainerProvider.TryResolve<IIssueConversationGuard>(out __state))
            __state.BeginConsequence();
    }

    [HarmonyPatch(typeof(ConversationSentence), nameof(ConversationSentence.RunConsequence))]
    [HarmonyFinalizer]
    private static void EndChoice(IIssueConversationGuard __state) => __state?.EndConsequence();

    [HarmonyPatch(typeof(ConversationSentence), nameof(ConversationSentence.RunConsequence))]
    [HarmonyPostfix]
    private static void Postfix(ConversationSentence __instance)
    {
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed())
            MessageBroker.Instance.Publish(__instance, new QuestAcceptanceJournalFlushRequested());
    }
}
