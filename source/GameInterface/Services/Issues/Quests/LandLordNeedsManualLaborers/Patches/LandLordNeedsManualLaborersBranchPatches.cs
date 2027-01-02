using Common;
using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Patches;

/// <summary>
/// Sends the owner's payment and headman choices to the server, which runs them as the owner. Gold, traits,
/// power and relations only change on the server.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LandLordNeedsManualLaborersBranchPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordNeedsManualLaborersBranchPatches>();

    // Vanilla's text id of the headman's answer to "Mind your own business", whose consequence lowers the relation
    internal const string RefusedLineId = "tLapkQqg";

    // Both of vanilla's payment lines run this, then complete the quest
    [HarmonyPatch(typeof(Quest), nameof(Quest.ApplyQuestSuccessConsequences))]
    [HarmonyPrefix]
    private static bool PaidPrefix(Quest __instance) => Before(__instance, LandLordNeedsManualLaborersBranch.Paid);

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestFailPlayerAcceptedCounterOffer))]
    [HarmonyPrefix]
    private static bool CounterOfferAcceptedPrefix(Quest __instance) =>
        Before(__instance, LandLordNeedsManualLaborersBranch.CounterOfferAccepted);

    [HarmonyPatch(typeof(Quest), nameof(Quest.ShareTheProfit))]
    [HarmonyPrefix]
    private static bool ProfitSharedPrefix(Quest __instance) => Before(__instance, LandLordNeedsManualLaborersBranch.ProfitShared);

    [HarmonyPatch(typeof(Quest), nameof(Quest.GetCounterOfferDialogFlow))]
    [HarmonyPostfix]
    private static void CounterOfferDialogPostfix(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsClient && __result != null) RewireRefusedLine(__instance, __result);
    }

    // The refusal's consequence is a lambda that reads the conversation hero, so it is rewired by its line
    internal static void RewireRefusedLine(Quest quest, DialogFlow flow)
    {
        var found = 0;
        foreach (var line in flow.Lines)
        {
            if (line.Text?.GetID() != RefusedLineId) continue;

            var original = line.ConsequenceDelegate;
            line.ConsequenceDelegate = () =>
            {
                if (Before(quest, LandLordNeedsManualLaborersBranch.CounterOfferRefused)) original?.Invoke();
            };
            found++;
        }

        if (found != 1)
            Logger.Error("Found {count} headman refusal lines for {quest}, its relation change stays on this client", found, quest.StringId);
    }

    // The server's ending replays on the owner, which must not pay or count the prisoners again
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnBeforeTimedOut))]
    [HarmonyPrefix]
    private static bool BeforeTimeoutPrefix() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimeoutPrefix() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFailed))]
    [HarmonyPrefix]
    private static bool FailedPrefix() => ModInformation.IsServer;

    private static bool Before(Quest quest, LandLordNeedsManualLaborersBranch branch) =>
        !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) || dispatcher.BeforeQuestBranch(quest, (byte)branch);
}
