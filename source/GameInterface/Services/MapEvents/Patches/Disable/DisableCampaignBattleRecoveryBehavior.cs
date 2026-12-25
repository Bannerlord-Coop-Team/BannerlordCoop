using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Patches.Disable;

[HarmonyPatch(typeof(CampaignBattleRecoveryBehavior))]
internal class DisableCampaignBattleRecoveryBehavior
{
    [HarmonyPatch(nameof(CampaignBattleRecoveryBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;

    // This listener gives a party with the right medicine perks XP for its wounded and horses for its dead.
    [HarmonyPatch(nameof(CampaignBattleRecoveryBehavior.OnMapEventEnded))]
    [HarmonyPrefix]
    static bool OnMapEventEndedPrefix(MapEvent mapEvent) => !PracticeBattles.IsPracticeBattle(mapEvent);
}
