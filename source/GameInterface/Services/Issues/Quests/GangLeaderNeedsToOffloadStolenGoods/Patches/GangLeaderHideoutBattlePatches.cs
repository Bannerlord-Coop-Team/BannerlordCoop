using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class GangLeaderHideoutBattlePatches
{
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnHideoutBattleCompleted))]
    [HarmonyPostfix]
    private static void HideoutBattleCompletedPostfix(BattleSideEnum winnerSide, HideoutEventComponent hideoutEventComponent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IGangLeaderHideoutBattleService>(out var battles))
            battles.HideoutBattleCompleted(winnerSide, hideoutEventComponent.MapEvent);
    }
}
