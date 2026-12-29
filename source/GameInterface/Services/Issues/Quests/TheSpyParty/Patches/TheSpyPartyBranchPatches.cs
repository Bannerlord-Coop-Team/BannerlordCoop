using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>Let the vanilla town menu choose the branch. Only the server runs its consequences.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TheSpyPartyBranchPatches
{
    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.PlayerFoundTheSpyAndKilledHim))]
    private static bool KilledSpy(Quest __instance) => BeforeBranch(__instance, TheSpyPartyBranch.KilledSpy);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.PlayerCouldNotFoundTheSpyAndKilledAnotherSuspect))]
    private static bool KilledInnocent(Quest __instance) => BeforeBranch(__instance, TheSpyPartyBranch.KilledInnocent);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.PlayerFoundTheSpyButLostTheFight))]
    private static bool LostToSpy(Quest __instance) => BeforeBranch(__instance, TheSpyPartyBranch.LostToSpy);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.PlayerCouldNotFoundTheSpyAndLostTheFight))]
    private static bool LostToInnocent(Quest __instance) => BeforeBranch(__instance, TheSpyPartyBranch.LostToInnocent);

    private static bool BeforeBranch(Quest quest, TheSpyPartyBranch branch)
    {
        if (ModInformation.IsServer) return true;
        if (!quest.IsOngoing || !quest._checkForBattleResult) return false;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return false;

        // Vanilla ends immediately. In co-op the menu can open again before the server replies.
        quest._checkForBattleResult = false;
        dispatcher.BeforeQuestBranch(quest, (byte)branch);
        return false;
    }
}
