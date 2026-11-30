using Common;
using GameInterface.Policies;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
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

    // The client's leave is blocked and comes back from the server as a synced value, so vanilla's OnSettlementLeft
    // never reaches the owner's quest. Run it here, ahead of the prefix that blocks the leave, as vanilla would.
    [HarmonyPatch(typeof(LeaveSettlementAction), nameof(LeaveSettlementAction.ApplyForParty))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static void LeavingSettlementPrefix(MobileParty mobileParty)
    {
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed() &&
            ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods))
            goods.OwnerLeavingSettlement(mobileParty);
    }

    // Every party joining a battle passes here, at the start or later, before a defeat can take it out
    [HarmonyPatch(typeof(MapEvent), nameof(MapEvent.AddInvolvedPartyInternal))]
    [HarmonyPostfix]
    private static void PartyJoinedBattlePostfix(MapEvent __instance, MapEventParty mapEventParty)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods))
            goods.PartyJoinedBattle(__instance, mapEventParty.Party);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnHideoutBattleCompleted))]
    [HarmonyPostfix]
    private static void HideoutBattleCompletedPostfix(BattleSideEnum winnerSide, HideoutEventComponent hideoutEventComponent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IGangLeaderGoodsService>(out var goods))
            goods.HideoutBattleCompleted(winnerSide, hideoutEventComponent.MapEvent);
    }
}
