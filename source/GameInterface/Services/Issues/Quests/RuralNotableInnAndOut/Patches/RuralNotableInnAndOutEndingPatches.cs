using Common;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut.Patches;

/// <summary>
/// The owner's client asks the server to settle the deed, and the gold, relation and loyalty of every ending change on the server only.
/// </summary>
internal static class RuralNotableInnAndOutEndingPatches
{
    internal static void AddPatches(IAutoSyncPatchCollector collector)
    {
        Add(nameof(Quest.PlayerPaid1000QuestSuccess), nameof(PaidGameHostPrefix));
        Add(nameof(Quest.PlayerWonTheBoardGame), nameof(WonBoardGamePrefix));
        Add(nameof(Quest.PlayerFailAfterBoardGame), nameof(LostBoardGamePrefix));

        // The owner's client reaches these two when it replays the server's ending
        Add(nameof(Quest.OnCompleteWithSuccess), nameof(ServerOnlyPrefix));
        Add(nameof(Quest.OnTimedOut), nameof(ServerOnlyPrefix));

        void Add(string ending, string prefix) => collector.AddPrefix(
            AccessTools.DeclaredMethod(typeof(Quest), ending),
            AccessTools.DeclaredMethod(typeof(RuralNotableInnAndOutEndingPatches), prefix));
    }

    private static bool PaidGameHostPrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.PaidGameHost);

    private static bool WonBoardGamePrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.WonBoardGame);

    private static bool LostBoardGamePrefix(Quest __instance) => BeforeBranch(__instance, RuralNotableInnAndOutBranch.LostBoardGame);

    private static bool ServerOnlyPrefix() => ModInformation.IsServer;

    private static bool BeforeBranch(Quest quest, RuralNotableInnAndOutBranch branch)
    {
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) || dispatcher.BeforeQuestBranch(quest, (byte)branch);
    }
}
