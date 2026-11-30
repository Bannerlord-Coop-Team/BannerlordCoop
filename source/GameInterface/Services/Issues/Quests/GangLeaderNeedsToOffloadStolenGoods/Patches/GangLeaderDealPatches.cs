using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderDealPatches
{
    // The client gold change is blocked, so the server takes the payment and the deal applies when it accepts
    [HarmonyPatch(typeof(Quest), nameof(Quest.GetHideoutLeaderDialogFlow))]
    [HarmonyPostfix]
    private static void HideoutLeaderDialogPostfix(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<IGangLeaderDealHandler>(out var deals))
            deals.RewireDealLines(__instance, __result);
    }
}
