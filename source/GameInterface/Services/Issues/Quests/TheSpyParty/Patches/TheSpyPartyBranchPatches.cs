using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>The owner's arena and the town menu share one pending result. Only the server runs its consequences.</summary>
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

        // Consume the result before sending so the town menu cannot submit it again while the reply is pending.
        quest._checkForBattleResult = false;
        dispatcher.BeforeQuestBranch(quest, (byte)branch);
        return false;
    }
}
