using Common;
using GameInterface.Services.BesiegerCamps.Extensions;
using HarmonyLib;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEventComponents.Patches;

[HarmonyPatch]
internal class SiegeEventComponentPatches
{
    // Vanilla puts additional besiegers on the relief side first, then moves them back.
    // Those two adds would replicate two memberships. Attached parties follow the leader's setter.
    [HarmonyPatch(typeof(SiegeOutsideEventComponent), nameof(SiegeOutsideEventComponent.AddMapEventParties))]
    [HarmonyPrefix]
    private static bool AddCampPartiesPrefix(SiegeOutsideEventComponent __instance)
    {
        var camp = __instance.MapEventSettlement.SiegeEvent.BesiegerCamp;
        if (ModInformation.IsClient || !camp.HasPlayer()) return true;

        foreach (var party in camp.GetInvolvedPartiesForEventType(MapEvent.BattleTypes.SiegeOutside))
        {
            if (party.MapEventSide == null && party.MobileParty.AttachedTo == null)
                party.MapEventSide = __instance.MapEvent.DefenderSide;
        }

        return false;
    }
}
