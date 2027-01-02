using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut.Patches;

/// <summary>
/// The owner's client asks the server to settle the deed, and the gold, relation and loyalty of every ending change on the server only.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class RuralNotableInnAndOutEndingPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerPaid1000QuestSuccess))]
    [HarmonyPrefix]
    private static bool PaidGameHostPrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.PaidGameHost);

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerWonTheBoardGame))]
    [HarmonyPrefix]
    private static bool WonBoardGamePrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.WonBoardGame);

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerFailAfterBoardGame))]
    [HarmonyPrefix]
    private static bool LostBoardGamePrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.LostBoardGame);

    // The owner's client reaches these two when it replays the server's ending
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnCompleteWithSuccess))]
    [HarmonyPrefix]
    private static bool CompleteWithSuccessPrefix() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimedOutPrefix() => ModInformation.IsServer;

    private static bool BeforeBranch(Quest quest, RuralNotableInnAndOutBranch branch)
    {
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) || dispatcher.BeforeQuestBranch(quest, (byte)branch);
    }
}
