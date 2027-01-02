using Common;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// Leaves a timeout to the server, so a client only ends its copy of the quest.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal class LandlordTrainingForRetainersTimeoutPatches
{
    // Vanilla opens the popup from here, and it would keep a client's quest open after the server timed it out
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnBeforeTimedOut))]
    [HarmonyPrefix]
    private static bool BeforeTimedOutPrefix(Quest __instance, ref bool doNotResolveTheQuest)
    {
        if (ModInformation.IsClient)
        {
            return false;
        }

        if (!ContainerProvider.TryResolve<LandlordTrainingForRetainersFinalizationProofStrategy>(out var proof))
        {
            return true;
        }

        doNotResolveTheQuest = proof.HoldsTimeout(__instance);
        return false;
    }

    // A client would take the borrowed troops from its own copy of the roster and apply the penalty again
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimedOutPrefix() => ModInformation.IsServer;
}
