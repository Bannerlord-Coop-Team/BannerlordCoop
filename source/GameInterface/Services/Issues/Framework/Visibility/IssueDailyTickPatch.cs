using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Visibility;

/// <summary>
/// The only patch on the issue daily tick. Clients advance their own issues, the server retries failed endings after the tick.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.DailyTick))]
internal class IssueDailyTickPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueDailyTickPatch>();

    [HarmonyPrefix]
    private static bool Prefix(IssueManager __instance, out IReadOnlyList<KeyValuePair<IssueBase, IssueOutcome>> __state)
    {
        __state = null;
        if (ModInformation.IsServer)
        {
            // Snapshot before vanilla's DailyTick runs so failures queued during this tick wait for the next day.
            if (ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings))
                __state = endings.SnapshotFailedEndings();
            return true;
        }
        if (!ContainerProvider.TryResolve<IClientIssueDailyTickService>(out var service))
        {
            Logger.Warning("Client issue daily tick service is unavailable, running the vanilla tick");
            return true;
        }

        service.Apply(__instance);
        return false;
    }

    // Void finalizer preserves any exception from DailyTick while still retrying failed endings queued before this tick.
    [HarmonyFinalizer]
    private static void Finalizer(
        IssueManager __instance,
        Exception __exception,
        IReadOnlyList<KeyValuePair<IssueBase, IssueOutcome>> __state)
    {
        if (ModInformation.IsClient) return;

        if (__state != null && __state.Count > 0 && ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings))
            endings.RetryFailedEndings(__state);

        if (__exception == null)
            MessageBroker.Instance.Publish(__instance, new IssueManagerDailyTicked());
    }
}
