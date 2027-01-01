using Common;
using GameInterface.Services.BesiegerCamps.Extensions;
using GameInterface.Services.MapEvents;
using GameInterface.Services.PartyBases.Extensions;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEventComponents.Patches;

[HarmonyPatch]
internal class SiegeEventComponentPatches
{
    // Vanilla switches the walls event to SiegeOutside when a defender joins from the map.
    // That would start a field mission for one party and change the result of the walls assault.
    [HarmonyPatch(typeof(SiegeAssaultEventComponent), nameof(SiegeAssaultEventComponent.OnAddInvolvedParty))]
    [HarmonyPrefix]
    private static bool KeepWallsBattlePrefix(SiegeAssaultEventComponent __instance, MapEventParty party, BattleSideEnum side)
    {
        if (side != BattleSideEnum.Defender || party.Party.MobileParty == null) return true;
        bool playerInvolved = party.Party.IsPlayerParty() || __instance.MapEvent.ContainsPlayerParty();
        return !playerInvolved;
    }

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
