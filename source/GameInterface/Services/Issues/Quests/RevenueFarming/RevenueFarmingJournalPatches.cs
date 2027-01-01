using Common;
using HarmonyLib;
using GameInterface.Policies;
using GameInterface.Services.Settlements.Interfaces;
using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade.GauntletUI;

namespace GameInterface.Services.Issues.Quests.RevenueFarming;

using Quest = RevenueFarmingIssueBehavior.RevenueFarmingIssueQuest;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithCancel))]
internal class RevenueFarmingCancellationLogPatch
{
    private static void Prefix(QuestBase __instance, TextObject cancelLog)
    {
        // Vanilla's all-raided cancellation leaves QUEST_GIVER unbound.
        if (__instance is Quest quest && cancelLog != null)
            StringHelpers.SetCharacterProperties("QUEST_GIVER", quest.QuestGiver.CharacterObject, cancelLog);
    }
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class RevenueFarmingDetachedDialoguePatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithQuest));
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithFail));
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithBetrayal));
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithCancel));
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithTimedOut));
        yield return AccessTools.Method(typeof(IssueBase), nameof(IssueBase.CompleteIssueWithStayAliveConditionsFailed));
    }

    private static void Prefix(IssueBase __instance)
    {
        if (ModInformation.IsServer ||
            !ContainerProvider.TryResolve<IRevenueFarmingSessionStore>(out var sessions) ||
            sessions.Get(__instance) is not { } session ||
            Campaign.Current.QuestManager.Quests.Contains(session.Quest)) return;
        Campaign.Current.ConversationManager.RemoveRelatedLines(session.Quest);
    }
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(QuestBase), nameof(QuestBase.RemoveTrackedObject))]
internal class RevenueFarmingRemoveTrackingPatch
{
    // The server never starts its quest, and an owner's replay can precede StartQuest.
    private static bool Prefix(QuestBase __instance, ITrackableCampaignObject trackedObject)
        => __instance is not Quest || __instance.IsTracked(trackedObject);
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
internal class RevenueFarmingFinalizationMenuPatch
{
    private static bool Prefix(Quest __instance)
    {
        if (ModInformation.IsServer || !ContainerProvider.TryResolve<IRevenueFarmingSessionStore>(out var sessions) ||
            !sessions.IsLocal(__instance)) return false;

        // Outside the map vanilla switches to village_outside instead of finishing the encounter.
        if (Game.Current.GameStateManager.ActiveState is not MapState) return true;
        if (!RevenueFarmingStateHandler.IsRevenueMenu(__instance, Campaign.Current.CurrentMenuContext?.GameMenu?.StringId)) return false;
        if (!ContainerProvider.TryResolve<ISettlementInterface>(out var settlements)) return true;
        settlements.LeaveQuestVillage();
        return false;
    }
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(GauntletQueryManager), nameof(GauntletQueryManager.OnLateTick))]
internal class RevenueFarmingPaymentInquiryCleanupPatch
{
    private static void Prefix(object ____activeQueryData, ref Queue<Tuple<Type, object, bool, bool>> ____inquiryQueue)
    {
        if (ModInformation.IsServer || !ContainerProvider.TryResolve<IRevenueFarmingSessionStore>(out var sessions)) return;
        if (____inquiryQueue.Any(item => IsClosedPayment(item.Item2, sessions)))
            ____inquiryQueue = new Queue<Tuple<Type, object, bool, bool>>(
                ____inquiryQueue.Where(item => !IsClosedPayment(item.Item2, sessions)));
        if (IsClosedPayment(____activeQueryData, sessions)) InformationManager.HideInquiry();
    }

    private static bool IsClosedPayment(object data, IRevenueFarmingSessionStore sessions) =>
        data is InquiryData inquiry && inquiry.AffirmativeAction?.Target is Quest quest &&
        (sessions.LocalQuest != quest || sessions.Get(quest)?.AwaitingPayment != true);
}
