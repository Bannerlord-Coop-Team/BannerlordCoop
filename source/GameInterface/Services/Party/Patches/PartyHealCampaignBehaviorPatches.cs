using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Party.Messages;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Party.Patches;

[HarmonyPatch(typeof(PartyHealCampaignBehavior))]
internal class PartyHealCampaignBehaviorPatches
{
    [HarmonyPatch(nameof(PartyHealCampaignBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;

    [HarmonyPatch(nameof(PartyHealCampaignBehavior.OnHourlyTick))]
    [HarmonyPrefix]
    public static bool OnHourlyTick(ref PartyHealCampaignBehavior __instance)
    {
        // Instead of MainParty.Party, manage on the server for all players
        var message = new PartyHealHourlyTick(__instance);
        MessageBroker.Instance.Publish(__instance, message);

        return false;
    }

    [HarmonyPatch(nameof(PartyHealCampaignBehavior.OnQuarterDailyPartyTick))]
    [HarmonyPrefix]
    public static bool OnQuarterDailyPartyTickPrefix(ref PartyHealCampaignBehavior __instance, MobileParty mobileParty)
    {
        // Avoid healing player parties
        var message = new PartyHealQuarterDailyTick(__instance, mobileParty);
        MessageBroker.Instance.Publish(__instance, message);

        return false;
    }

    // The healing after a won battle would leave a practice winner healthier than before.
    [HarmonyPatch(nameof(PartyHealCampaignBehavior.OnBattleEndCheckPerkEffects))]
    [HarmonyPrefix]
    static bool OnBattleEndCheckPerkEffectsPrefix(MapEvent mapEvent) => !PracticeBattles.IsPracticeBattle(mapEvent);
}
