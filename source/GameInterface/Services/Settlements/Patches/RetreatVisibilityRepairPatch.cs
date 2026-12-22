using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements.Patches;

/// <summary>
/// Saves made before 1.5 can hold the retreat hidden; 1.5 makes settlements visible on a new game
/// </summary>
[HarmonyPatch(typeof(CampaignEventDispatcher))]
internal class RetreatVisibilityRepairPatch
{
    [HarmonyPatch(nameof(CampaignEventDispatcher.OnGameLoaded))]
    
    [HarmonyPrefix]
    public static void RevealRetreat()
    {
        if (ModInformation.IsClient) return;

        var retreat = Settlement.Find(CampaignData.RetreatSettlement);
        if (retreat == null) return;

        retreat.IsVisible = true;
    }
}
