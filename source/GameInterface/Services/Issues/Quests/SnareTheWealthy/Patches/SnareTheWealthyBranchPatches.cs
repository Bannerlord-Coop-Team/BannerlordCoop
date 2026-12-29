using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Patches;

/// <summary>Only the server may apply a reward, relationship or trait change.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class SnareTheWealthyBranchPatches
{
    [HarmonyPatch(nameof(Quest.OnSuccess1))]
    [HarmonyPrefix]
    private static bool RobbedCaravan(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.RobbedCaravan);

    [HarmonyPatch(nameof(Quest.OnFail1))]
    [HarmonyPrefix]
    private static bool LostEscort(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.LostEscort);

    [HarmonyPatch(nameof(Quest.OnFail2))]
    [HarmonyPrefix]
    private static bool SavedCaravan(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.SavedCaravan);

    [HarmonyPatch(nameof(Quest.OnFail3))]
    [HarmonyPrefix]
    private static bool TookEverything(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.TookEverything);

    [HarmonyPatch(nameof(Quest.OnFail4))]
    [HarmonyPrefix]
    private static bool LostWithGang(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.LostWithGang);

    [HarmonyPatch(nameof(Quest.OnFail5))]
    [HarmonyPrefix]
    private static bool LostWithCaravan(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.LostWithCaravan);

    [HarmonyPatch(nameof(Quest.OnFail6))]
    [HarmonyPrefix]
    private static bool LostAgainstBoth(Quest __instance) =>
        BeforeBranch(__instance, SnareTheWealthyBranch.LostAgainstBoth);

    private static bool BeforeBranch(Quest quest, SnareTheWealthyBranch branch)
    {
        if (ModInformation.IsServer) return true;
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(quest, (byte)branch);
        return false;
    }
}
