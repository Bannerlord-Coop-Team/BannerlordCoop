using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Forwards vanilla's quest completion dispatch to the outcome dispatcher.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnQuestCompleted))]
internal class QuestCompletedDispatchPatch
{
    [HarmonyPrefix]
    private static void Prefix(QuestBase quest, out QuestCompletionDispatchSnapshot __state)
    {
        __state = ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)
            ? dispatcher.BeforeQuestCompletionDispatch(quest)
            : default;
    }

    [HarmonyFinalizer]
    private static void Finalizer(QuestBase quest, QuestBase.QuestCompleteDetails detail,
        QuestCompletionDispatchSnapshot __state, Exception __exception)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.AfterQuestCompletionDispatch(quest, detail, __state, __exception);
    }
}
