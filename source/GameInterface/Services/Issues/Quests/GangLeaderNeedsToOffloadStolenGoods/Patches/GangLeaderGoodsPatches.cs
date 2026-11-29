using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderGoodsPatches
{
    // Vanilla's text ids of the hideout leader's answers to paying and to refusing to pay
    private const string PaidLineId = "21Y4tWE9";
    private const string FightLineId = "M8j6J8aN";

    // The client gold change is blocked, so the server takes the payment and the deal applies when it accepts
    [HarmonyPatch(typeof(Quest), nameof(Quest.GetHideoutLeaderDialogFlow))]
    [HarmonyPostfix]
    private static void HideoutLeaderDialogPostfix(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsServer) return;

        foreach (var line in __result.Lines)
        {
            var id = line.Text?.GetID();
            if (id != PaidLineId && id != FightLineId) continue;

            var fight = id == FightLineId;
            line.ConsequenceDelegate = () =>
            {
                if (ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods)) goods.RequestDeal(__instance, fight);
            };
        }
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void MapEventStartedPostfix(MapEvent mapEvent) => ObserveBattle(mapEvent);

    // Catches an owner who joined after the start, before the defeated side is taken out of the battle
    [HarmonyPatch(typeof(MapEvent), nameof(MapEvent.OnBattleWon))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static void BattleWonPrefix(MapEvent __instance) => ObserveBattle(__instance);

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnHideoutBattleCompleted))]
    [HarmonyPostfix]
    private static void HideoutBattleCompletedPostfix(BattleSideEnum winnerSide, HideoutEventComponent hideoutEventComponent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods))
            goods.HideoutBattleCompleted(winnerSide, hideoutEventComponent.MapEvent);
    }

    private static void ObserveBattle(MapEvent mapEvent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods))
            goods.ObserveBattle(mapEvent);
    }
}
