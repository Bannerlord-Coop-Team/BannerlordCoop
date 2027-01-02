using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.StartIssueWithQuest))]
internal class StartIssueWithQuestDispatchPatch
{
    [HarmonyPrefix]
    private static bool Prefix(IssueBase __instance, ref bool __result)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed() ||
            !ContainerProvider.TryResolve<IQuestTypeRegistry>(out var registry) ||
            !registry.TryGet(__instance.GetType(), out var descriptor)) return true;

        if (!__instance.IsOngoingWithoutQuest)
        {
            if (!ContainerProvider.TryResolve<IIssueConversationGuard>(out var conversationGuard)) return true;
            conversationGuard.EndUnavailableAccept(__instance.IssueOwner);
        }
        else if (descriptor.QuestSolutionAcceptStrategy is IQuestHeroAcceptStrategy)
        {
            // The quest builds its offer line from the heroes in its constructor.
            MessageBroker.Instance.Publish(__instance, new QuestSolutionAcceptTriggered(__instance));
        }
        else return true;

        // IssueManager treats false as a failed offer and finalizes the existing issue.
        __result = true;
        return false;
    }

    [HarmonyPostfix]
    private static void Postfix(IssueBase __instance, bool __runOriginal)
    {
        if (ModInformation.IsServer || !__runOriginal)
        {
            return;
        }

        if (CallOriginalPolicy.IsOriginalAllowed())
        {
            return;
        }

        MessageBroker.Instance.Publish(__instance, new QuestSolutionAcceptTriggered(__instance));
    }
}
