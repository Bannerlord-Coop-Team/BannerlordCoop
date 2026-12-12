using Common;
using Common.Logging;
using HarmonyLib;
using NavalDLC;
using NavalDLC.CampaignBehaviors;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Naval.CampaignBehaviors.Patches;

[HarmonyPatch(typeof(FishingPartyCampaignBehavior))]
[HarmonyPatchCategory(GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY)]
internal class FishingPartyCampaignBehaviorPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<FishingPartyCampaignBehaviorPatches>();

    [HarmonyPatch(nameof(FishingPartyCampaignBehavior.OnDailySettlementTick))]
    [HarmonyPrefix]
    public static bool OnDailySettlementTickPrefix() => ModInformation.IsServer;

    [HarmonyPatch(nameof(FishingPartyCampaignBehavior.OnHourlyTickParty))]
    [HarmonyPrefix]
    public static bool OnHourlyTickPartyPrefix() => ModInformation.IsServer;

    [HarmonyPatch(nameof(FishingPartyCampaignBehavior.OnGameEarlyLoaded))]
    [HarmonyPrefix]
    public static bool OnGameEarlyLoadedPrefix() => ModInformation.IsServer;

    // Saves from before PartyBehaviorPatch.RepairInvalidSettlementTarget stopped sending sea-only parties to the gate can hold
    // a fishing party sailing to land, which the hourly tick waits on forever, so its drop-off is restarted at the port
    [HarmonyPatch(nameof(FishingPartyCampaignBehavior.OnGameEarlyLoaded))]
    [HarmonyPostfix]
    public static void OnGameEarlyLoadedPostfix(FishingPartyCampaignBehavior __instance)
    {
        if (ModInformation.IsClient) return;

        foreach (var party in MobileParty.AllVillagerParties)
        {
            if (party.PartyComponent is not FishingPartyComponent fishingParty ||
                party.DefaultBehavior != AiBehavior.GoToPoint ||
                !party.TargetPosition.IsOnLand)
                continue;

            Logger.Warning("Restarting drop-off for fishing party {PartyId} stuck sailing to land at {Target}", party.StringId, party.TargetPosition);
            __instance.StartDropOff(fishingParty);
        }
    }
}
