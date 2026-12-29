using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.GameMenus;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Patches;

/// <summary>Leave the dialogue and town menus to the owner. Only the server pays.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal static class RivalGangMovingInBranchPatches
{
    [HarmonyPatch(nameof(Quest.OnQuestSucceeded))]
    [HarmonyPrefix]
    private static bool Success(Quest __instance) => BeforeBranch(__instance, Branch.HandIn);

    [HarmonyPatch(nameof(Quest.OnBattleWonWithBetrayal))]
    [HarmonyPrefix]
    private static bool BetrayalWon(Quest __instance) => BeforeBranch(__instance, Branch.BetrayalVictory);

    [HarmonyPatch(nameof(Quest.OnBattleLostWithBetrayal))]
    [HarmonyPrefix]
    private static bool BetrayalLost(Quest __instance) => BeforeBranch(__instance, Branch.BetrayalDefeat);

    [HarmonyPatch(nameof(Quest.OnQuestFailedWithDefeat))]
    [HarmonyPrefix]
    private static bool Defeat(Quest __instance) => BeforeBranch(__instance, Branch.LoyalDefeat);

    [HarmonyPatch(nameof(Quest.OnPlayerAttackedQuestGiverAlley))]
    [HarmonyPrefix]
    private static bool AttackedGiver(Quest __instance) => BeforeBranch(__instance, Branch.AttackedGiver);

    private static bool BeforeBranch(Quest quest, Branch branch)
    {
        if (ModInformation.IsServer) return true;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return false;
        dispatcher.BeforeQuestBranch(quest, (byte)branch);
        if (branch == Branch.HandIn)
        {
            GameMenu.ExitToLast();
            GameMenu.ActivateGameMenu("town");
        }
        else if (branch != Branch.AttackedGiver) GameMenu.SwitchToMenu("town");
        return false;
    }
}
