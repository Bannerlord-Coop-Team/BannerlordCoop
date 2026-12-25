using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Patches.Disable;

[HarmonyPatch(typeof(DisorganizedStateCampaignBehavior))]
internal class DisableDisorganizedStateCampaignBehavior
{
    // Shouldn't need to patch the uses of MobileParty.MainParty for this campaign behavior.
    // Vanilla assumes the campaign map will be paused for the duration of a battle with only one player, 
    // and makes involved parties disorganized at the start of the player MapEvent/battle.
    // Leaving it like this instead means any involved player parties become disorganized only when a MapEvent ends.
    [HarmonyPatch(nameof(DisorganizedStateCampaignBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;

    // This listener slows both sides down on the map after a battle that cost either of them troops.
    [HarmonyPatch(nameof(DisorganizedStateCampaignBehavior.OnMapEventEnd))]
    [HarmonyPrefix]
    static bool OnMapEventEndPrefix(MapEvent mapEvent) => !PracticeBattles.IsPracticeBattle(mapEvent);
}