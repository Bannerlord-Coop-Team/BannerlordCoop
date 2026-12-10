using Common;
using GameInterface.Services.Party;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;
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
    // Set only once vanilla returns, so the party screen commit built right after tells the server it is a hand-in
    [HarmonyPatch(typeof(Quest), nameof(Quest.DoneClicked))]
    [HarmonyPostfix]
    private static void HandInPostfix(Quest __instance)
    {
        if (ContainerProvider.TryResolve<IPartyCommitHandIn>(out var handIn))
        {
            handIn.Set(IssueManager.GetIssueOfQuest(__instance));
        }
    }

    // The server decides a timeout from its own recruit count, a client replays its outcome
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnBeforeTimedOut))]
    [HarmonyPrefix]
    private static bool BeforeTimedOutPrefix() => ModInformation.IsServer;
}
