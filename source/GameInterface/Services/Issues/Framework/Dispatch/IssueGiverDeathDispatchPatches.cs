using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Delegates the hero-death relay, giver cancellation and hourly retries to the session service.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class IssueGiverDeathDispatchPatches
{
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
