using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MobileParties.Extensions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents;

public static class RaidMapEventExtensions
{
    public static bool IsOpenMapEvent(this MapEvent mapEvent) =>
        mapEvent != null && !mapEvent.IsFinalized && mapEvent.BattleState == BattleState.None;

    public static bool HasActiveServerSimulation(this MapEvent mapEvent) =>
        mapEvent?.BattleObserver is ForwardingBattleObserver;

    public static bool HasMultiplePlayerParties(this MapEvent mapEvent)
    {
        if (mapEvent?.AttackerSide == null || mapEvent.DefenderSide == null)
            return false;

        var playerParties = 0;
        playerParties += CountPlayerParties(mapEvent.AttackerSide);
        if (playerParties > 1)
            return true;

        playerParties += CountPlayerParties(mapEvent.DefenderSide);
        return playerParties > 1;
    }

    public static bool IsVillageHostileAction(this MapEvent mapEvent)
    {
        return mapEvent.IsRaidHostileAction() || mapEvent.IsForceHostileAction();
    }

    public static bool IsForceHostileAction(this MapEvent mapEvent)
    {
        return mapEvent?.Component is ForceVolunteersEventComponent ||
               mapEvent?.Component is ForceSuppliesEventComponent;
    }

    public static bool IsRaidHostileAction(this MapEvent mapEvent)
    {
        return mapEvent?.Component is RaidEventComponent;
    }

    public static bool IsUnsupportedMultiPlayerHostileAction(this MapEvent mapEvent)
    {
        return mapEvent.IsForceHostileAction() && mapEvent.HasMultiplePlayerParties();
    }

    public static bool IsActiveSlowVillageRaid(this MapEvent mapEvent)
    {
        return mapEvent?.Component is RaidEventComponent &&
               !mapEvent.HasWinner &&
               (!HasDefenderTroops(mapEvent) || IsRaidAiInterventionSuppressed(mapEvent));
    }

    public static bool IsUnopposedVillageRaid(this MapEvent mapEvent)
    {
        return mapEvent?.Component is RaidEventComponent &&
               !mapEvent.HasWinner &&
               !HasDefenderTroops(mapEvent);
    }

    private static bool HasDefenderTroops(MapEvent mapEvent)
    {
        return mapEvent.DefenderSide?.TroopCount > 0;
    }

    public static bool IsRaidAiInterventionSuppressed(this MapEvent mapEvent)
    {
        return mapEvent?.Component is RaidEventComponent &&
               !mapEvent.HasWinner &&
               !MapEventConfig.AllowRaidAiIntervention &&
               mapEvent.ContainsPlayerParty() &&
               !HasDefenderPlayerParty(mapEvent);
    }

    private static bool HasDefenderPlayerParty(MapEvent mapEvent)
    {
        if (mapEvent.DefenderSide?.Parties == null)
            return false;

        foreach (var mapEventParty in mapEvent.DefenderSide.Parties)
        {
            if (mapEventParty.Party?.MobileParty?.IsPlayerParty() == true)
                return true;
        }

        return false;
    }

    private static int CountPlayerParties(MapEventSide side)
    {
        var count = 0;
        foreach (var mapEventParty in side.Parties)
        {
            var mobileParty = mapEventParty.Party?.MobileParty;
            if (mobileParty != null && mobileParty.IsPlayerParty())
                count++;
        }

        return count;
    }
}