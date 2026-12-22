using Common;
using Common.Util;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// The owner's client asks the server to run its choice about the borrowed troops instead of running it itself.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal class LandlordTrainingForRetainersBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.CompleteQuestSuccessfully))]
    [HarmonyPrefix]
    private static bool TroopsSentBackPrefix(Quest __instance) => BeforeBranch(__instance, LandlordTrainingForRetainersBranch.TroopsSentBack);

    [HarmonyPatch(typeof(Quest), nameof(Quest.EpicFail))]
    [HarmonyPrefix]
    private static bool TroopsKeptPrefix(Quest __instance) => BeforeBranch(__instance, LandlordTrainingForRetainersBranch.TroopsKept);

    [HarmonyPatch(typeof(Quest), nameof(Quest.Fail))]
    [HarmonyPrefix]
    private static bool TroopsLostPrefix(Quest __instance)
    {
        // A client applies each replicated settlement leave under AllowedThread, where vanilla's lost troops check would run Fail locally
        if (ModInformation.IsClient && AllowedThread.IsThisThreadAllowed())
        {
            return false;
        }

        return BeforeBranch(__instance, LandlordTrainingForRetainersBranch.TroopsLost);
    }

    private static bool BeforeBranch(Quest quest, LandlordTrainingForRetainersBranch branch)
    {
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) || dispatcher.BeforeQuestBranch(quest, (byte)branch);
    }
}
