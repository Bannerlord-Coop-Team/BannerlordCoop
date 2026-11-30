using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Delegates giver death and cancellation retries to the session service.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class IssueGiverDeathDispatchPatches
{
    [HarmonyPatch(typeof(IssueManager), nameof(IssueManager.OnHeroKilled))]
    [HarmonyPrefix]
    private static bool Prefix(Hero victim, out (IssueBase Issue, IDisposable Owner) __state)
    {
        // Read first, since the cancel clears the giver's issue
        var issue = victim.Issue;
        if (!ContainerProvider.TryResolve<IIssueCancellationCoordinator>(out var coordinator))
        {
            __state = (issue, null);
            return true;
        }

        var runVanilla = coordinator.BeforeGiverDeath(victim, out var owner);
        __state = (issue, owner);
        return runVanilla;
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
