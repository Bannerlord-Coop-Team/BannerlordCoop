using Common;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Asks running quests about hero deaths and dispatches giver cancellations and retries.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class IssueGiverDeathDispatchPatches
{
    // IssueManager visits every issue. QuestManager only asks quests that ran StartQuest.
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanDieInfoIsRequested))]
    [HarmonyPostfix]
    private static void CanHeroDiePostfix(IssueBase __instance, Hero hero,
        KillCharacterAction.KillCharacterActionDetail causeOfDeath, ref bool result)
    {
        if (ModInformation.IsClient || !result) return;

        var quest = __instance.IssueQuest;
        if (quest != null && quest.IsOngoing && !Campaign.Current.QuestManager.Quests.Contains(quest))
            quest.OnHeroCanDieInfoIsRequested(hero, causeOfDeath, ref result);
    }

    [HarmonyPatch(typeof(IssueManager), nameof(IssueManager.OnHeroKilled))]
    [HarmonyPrefix]
    private static bool Prefix(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail,
        bool showNotification, out (IssueBase Issue, IDisposable Owner) __state)
    {
        __state = (victim.Issue, null);
        if (!ContainerProvider.TryResolve<IIssueCancellationCoordinator>(out var coordinator)) return true;

        return coordinator.BeforeHeroKilled(victim, killer, detail, showNotification, out __state.Owner);
    }

    // Vanilla cancels the quest inline, so a throw there would otherwise leave it unannounced and unwind the death
    [HarmonyPatch(typeof(IssueManager), nameof(IssueManager.OnHeroKilled))]
    [HarmonyFinalizer]
    private static Exception Finalizer((IssueBase Issue, IDisposable Owner) __state, Exception __exception)
    {
        if (ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings))
            return endings.EndAfterThrow(__state.Issue, IssueOutcome.QuestCancel, __state.Owner, __exception);

        __state.Owner?.Dispose();
        return __exception;
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.HourlyTick))]
    [HarmonyPostfix]
    private static void RetryPostfix()
    {
        if (ContainerProvider.TryResolve<IIssueCancellationCoordinator>(out var coordinator)) coordinator.Retry();
    }
}
