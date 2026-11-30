using Common;
using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderDealPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderDealPatches>();

    // Vanilla's text ids of the hideout leader's answers to paying and to refusing to pay
    private const string PaidLineId = "21Y4tWE9";
    private const string FightLineId = "M8j6J8aN";

    // The client gold change is blocked, so the server takes the payment and the deal applies when it accepts
    [HarmonyPatch(typeof(Quest), nameof(Quest.GetHideoutLeaderDialogFlow))]
    [HarmonyPostfix]
    private static void HideoutLeaderDialogPostfix(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsServer || !ContainerProvider.TryResolve<IGangLeaderDealHandler>(out var deals)) return;

        var rewired = 0;
        foreach (var line in __result.Lines)
        {
            var id = line.Text?.GetID();
            if (id != PaidLineId && id != FightLineId) continue;

            var deal = id == PaidLineId ? GangLeaderDeal.Pay : GangLeaderDeal.Fight;
            line.ConsequenceDelegate = () => deals.RequestDeal(__instance, deal);
            rewired++;
        }

        if (rewired != 2)
            Logger.Error("Found {count} of the hideout leader's two deal lines for {quest}, the rest stay on this client", rewired, __instance.StringId);
    }
}
