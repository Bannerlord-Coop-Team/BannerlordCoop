using Common;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

// The server fails the quest from its own hideout battle result, see GangLeaderHideoutBattleService
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.FailQuestByLosingHideoutBattle))]
internal class GangLeaderNeedsToOffloadStolenGoodsFailByLosingHideoutBattlePatch
{
    [HarmonyPrefix]
    private static bool Prefix() => ModInformation.IsServer;
}
