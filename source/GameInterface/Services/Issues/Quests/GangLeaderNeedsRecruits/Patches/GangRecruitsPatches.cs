using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits.Patches;

/// <summary>
/// Hands the gang leader's recruit hand-in and payment to the server, which counts the recruits and pays from its
/// own count.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangRecruitsPatches
{
    // Sent before the party screen commit, so the server knows that commit is a hand-in
    [HarmonyPatch(typeof(Quest), nameof(Quest.DoneClicked))]
    [HarmonyPrefix]
    private static void HandInPrefix(Quest __instance)
    {
        if (ContainerProvider.TryResolve<IGangRecruitsProgress>(out var progress))
        {
            progress.RequestHandIn(__instance);
        }
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.ApplyQuestSuccessConsequences))]
    [HarmonyPrefix]
    private static bool PaidPrefix(Quest __instance)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
        {
            return true;
        }

        return dispatcher.BeforeQuestBranch(__instance, (byte)GangRecruitsBranch.Paid);
    }

    // The server decides a timeout from its own recruit count, a client replays its outcome
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnBeforeTimedOut))]
    [HarmonyPrefix]
    private static bool BeforeTimedOutPrefix() => ModInformation.IsServer;
}
