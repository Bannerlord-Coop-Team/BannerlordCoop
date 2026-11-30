using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Visibility;

/// <summary>
/// The only patch on the issue daily tick. Clients advance their own issues, the server retries failed endings before vanilla runs.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.DailyTick))]
internal class IssueDailyTickPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueDailyTickPatch>();

    [HarmonyPrefix]
    private static bool Prefix(IssueManager __instance)
    {
        if (ModInformation.IsServer)
        {
            if (ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings))
                endings.RetryFailedEndings();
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

    // Publish after a successful server tick while preserving any exception from vanilla.
    [HarmonyFinalizer]
    private static void Finalizer(IssueManager __instance, Exception __exception)
    {
        if (ModInformation.IsServer && __exception == null)
            MessageBroker.Instance.Publish(__instance, new IssueManagerDailyTicked(__instance));
    }
}
