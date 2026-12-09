using Common;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits.Patches;

/// <summary>
/// Hands the gang leader's recruit hand-in and timeout to the server, which counts the recruits and decides from its
/// own count.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderNeedsRecruitsAuthorityPatches
{
    // Sent before the party screen commit, so the server knows that commit is a hand-in
    [HarmonyPatch(typeof(Quest), nameof(Quest.DoneClicked))]
    [HarmonyPrefix]
    private static void HandInPrefix(Quest __instance)
    {
        if (ContainerProvider.TryResolve<IGangRecruitsHandInRequester>(out var requester))
        {
            requester.RequestHandIn(__instance);
        }
    }

    // The server decides a timeout from its own recruit count, a client replays its outcome
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnBeforeTimedOut))]
    [HarmonyPrefix]
    private static bool BeforeTimedOutPrefix() => ModInformation.IsServer;
}
