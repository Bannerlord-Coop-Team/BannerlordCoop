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
    [HarmonyPatch(nameof(Quest.StartAlleyBattle))]
    [HarmonyPrefix]
    private static bool Start(Quest __instance)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(__instance, (byte)Branch.StartFight);
        return false;
    }

    [HarmonyPatch(nameof(Quest.OnQuestSucceeded))]
    [HarmonyPrefix]
    private static bool Success(Quest __instance)
    {
        if (ModInformation.IsServer) return true;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return false;
        dispatcher.BeforeQuestBranch(__instance, (byte)Branch.HandIn);
        GameMenu.ExitToLast();
        GameMenu.ActivateGameMenu("town");
        return false;
    }
}
