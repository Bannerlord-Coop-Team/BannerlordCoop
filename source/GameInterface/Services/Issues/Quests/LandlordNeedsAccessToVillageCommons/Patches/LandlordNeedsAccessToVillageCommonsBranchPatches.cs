using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Encounters;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Patches;

/// <summary>Only the owner's encounter closes locally. The server applies the chosen ending.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LandlordNeedsAccessToVillageCommonsBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.SuccessWithVillagersSurrender))]
    [HarmonyPrefix]
    private static bool Surrender(Quest __instance) =>
        BeforeBranch(__instance, LandlordNeedsAccessToVillageCommonsBranch.VillagersSurrender);

    [HarmonyPatch(typeof(Quest), nameof(Quest.FailWithAcceptingCounterOffer))]
    [HarmonyPrefix]
    private static bool CounterOffer(Quest __instance) =>
        BeforeBranch(__instance, LandlordNeedsAccessToVillageCommonsBranch.AcceptCounterOffer);

    private static bool BeforeBranch(Quest quest, LandlordNeedsAccessToVillageCommonsBranch branch)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(quest, (byte)branch)) return true;

        if (PlayerEncounter.Current != null) PlayerEncounter.LeaveEncounter = true;
        return false;
    }
}
