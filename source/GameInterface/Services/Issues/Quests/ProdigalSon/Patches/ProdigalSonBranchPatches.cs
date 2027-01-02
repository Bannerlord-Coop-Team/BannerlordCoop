using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>Send the chosen ending to the server before vanilla applies its effects.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class ProdigalSonBranchPatches
{
    [HarmonyPatch(nameof(Quest.FinishQuestSuccess1))]
    [HarmonyPrefix]
    private static bool FreedSon(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.FreedSon);

    [HarmonyPatch(nameof(Quest.FinishQuestSuccess3))]
    [HarmonyPrefix]
    private static bool Persuaded(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.Persuaded);

    [HarmonyPatch(nameof(Quest.FinishQuestSuccess4))]
    [HarmonyPrefix]
    private static bool PaidDebt(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.PaidDebt);

    [HarmonyPatch(nameof(Quest.FinishQuestFail2))]
    [HarmonyPrefix]
    private static bool LostFight(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.LostFight);

    private static bool BeforeBranch(Quest quest, ProdigalSonBranch branch) =>
        !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
        dispatcher.BeforeQuestBranch(quest, (byte)branch);
}
