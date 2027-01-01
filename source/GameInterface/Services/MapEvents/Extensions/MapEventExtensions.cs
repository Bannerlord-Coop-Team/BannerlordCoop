using GameInterface.Services.PartyBases.Extensions;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents.Extensions;

public static class MapEventExtensions
{
    /// <summary>Whether the map event is still live and undecided.</summary>
    public static bool IsOpen(this MapEvent mapEvent)
        => mapEvent != null && !mapEvent.IsFinalized && mapEvent.BattleState == BattleState.None;

    /// <summary>Whether this map event uses the siege-style join flow.</summary>
    public static bool IsSiegeStyleJoin(this MapEvent mapEvent)
        => mapEvent.IsSiegeAssault || mapEvent.IsSallyOut ||
            mapEvent.Component is SiegeAssaultEventComponent or SiegeOutsideEventComponent;

    /// <summary>The besiegers defend the camp in the field and attack the settlement at the walls.</summary>
    public static BattleSideEnum CampSide(this MapEvent mapEvent)
    {
        var leader = mapEvent.MapEventSettlement?.SiegeEvent?.BesiegerCamp?.LeaderParty?.Party;
        if (leader?.MapEvent == mapEvent) return leader.Side;

        // An outside defender changes the reported battle type while the assault keeps its sides.
        return mapEvent.IsSiegeAssault || mapEvent.Component is SiegeAssaultEventComponent
            ? BattleSideEnum.Attacker : BattleSideEnum.Defender;
    }

    public static bool IsClosedToNewParties(this MapEvent mapEvent) =>
        mapEvent.IsSiegeAmbush || mapEvent.IsSiegeKeepStage();

    /// <summary>Only the walls and land battles around the camp admit parties from the map.</summary>
    public static bool CanJoinSiegeFromMap(this MapEvent mapEvent)
        => mapEvent.IsOpen() && mapEvent.IsSiegeStyleJoin() && !mapEvent.IsClosedToNewParties() &&
            !mapEvent.IsNavalMapEvent && !mapEvent.HasCalculatedResults();

    /// <summary>Whether the battle's results were calculated or applied, after which no battle report may change what they read.</summary>
    public static bool HasCalculatedResults(this MapEvent mapEvent)
        => mapEvent._mapEventResultsCalculated || mapEvent._mapEventResultsApplied;

    /// <summary>The town location the keep battle is fought in.</summary>
    public const string LordsHallLocationId = "lordshall";

    /// <summary>Whether a siege assault can fall back into the keep: the town has a lord's hall and no player defends it.</summary>
    public static bool CanFallBackToKeep(this MapEvent mapEvent)
    {
        if (!mapEvent.IsSiegeAssault) return false;

        bool hasLordsHall = mapEvent.MapEventSettlement?.LocationComplex?.GetLocationWithId(LordsHallLocationId) != null;
        bool playerDefends = mapEvent.DefenderSide.Parties.Any(party => party.Party.IsPlayerParty());
        return hasLordsHall && !playerDefends;
    }

    /// <summary>Whether a siege assault is still being fought, with no result applied to it yet.</summary>
    public static bool IsRunningSiegeAssault(this MapEvent mapEvent)
        => mapEvent.IsSiegeAssault && !mapEvent.IsFinalized && mapEvent.BattleState == BattleState.None;

    /// <summary>Whether this assault is on the siege's settlement and the given siege side has no healthy troops.</summary>
    public static bool HasEmptySiegeSide(this MapEvent mapEvent, SiegeEvent siege, BattleSideEnum side)
        => mapEvent.IsSiegeAssault && siege != null &&
            mapEvent.MapEventSettlement == siege.BesiegedSettlement &&
            !siege.GetSiegeEventSide(side)
                .GetInvolvedPartiesForEventType().Any(party => party.NumberOfHealthyMembers > 0);

    /// <summary>Whether a siege assault is still fought at its walls.</summary>
    public static bool IsSiegeWallsStage(this MapEvent mapEvent)
        => mapEvent.IsSiegeAssault && mapEvent.MapEventSettlement?.CurrentSiegeState == Settlement.SiegeState.OnTheWalls;

    /// <summary>
    /// Whether the completion barrier concludes a defender pull-back reported here once every mission member reported it:
    /// a finished ambush, or walls that fell back to the keep.
    /// </summary>
    public static bool ConcludesPullBackOnServer(this MapEvent mapEvent)
        => mapEvent.IsSiegeAmbush || mapEvent.IsSiegeWallsStage();

    /// <summary>
    /// Whether the server holds a client's pull-back unapplied: a finished ambush, or walls falling back to the keep,
    /// including a walls report that lands after the keep opened.
    /// </summary>
    public static bool HoldsPullBackOnServer(this MapEvent mapEvent)
        => mapEvent.IsSiegeAmbush || mapEvent.CanFallBackToKeep();

    /// <summary>Whether a siege assault is past its walls and fought in the lord's hall.</summary>
    public static bool IsSiegeKeepStage(this MapEvent mapEvent)
        => mapEvent.IsSiegeAssault && mapEvent.MapEventSettlement?.CurrentSiegeState == Settlement.SiegeState.InTheLordsHall;

    /// <summary>Whether the battle is a send troops hideout raid.</summary>
    public static bool IsSendTroopsHideout(this MapEvent mapEvent)
        => mapEvent.Component is HideoutEventComponent { IsSendTroops: true };

    /// <summary>Whether the party has no hull to fight from in this naval battle, because co-op fields only each player's own ships.</summary>
    public static bool IsNavalBattleWithoutShips(this MapEvent mapEvent, MobileParty party)
        => mapEvent.IsNavalMapEvent && party.Ships.Count == 0;

    /// <summary>Whether a player on either side waits for the server's results instead of applying its own: hideout and naval battles.</summary>
    public static bool WaitsForServerResults(this MapEvent mapEvent)
        => mapEvent.IsHideoutBattle || mapEvent.IsNavalMapEvent;

    /// <summary>Whether the local party fought a field battle from inside a village.</summary>
    internal static bool IsVillageFieldBattle(this MapEvent mapEvent)
        => mapEvent?.Component is FieldBattleEventComponent && MobileParty.MainParty?.CurrentSettlement?.IsVillage == true;

    /// <summary>Whether the party leads its map event side.</summary>
    public static bool LeadsItsMapEventSide(this PartyBase party)
        => party.MapEventSide?.LeaderParty == party;

    /// <summary>
    /// Finds a party's MapEventParty on either side of the event, without going through PartiesOnSide(side) —
    /// safe to call even after the party's own MapEventSide has already been nulled elsewhere.
    /// </summary>
    public static MapEventParty FindMapEventParty(this MapEvent mapEvent, PartyBase party)
        => mapEvent.FindMapEventParty(party, out _);

    /// <summary>
    /// Overload that also returns the side the party was found on, so callers can read side-level figures
    /// (e.g. total contribution) without re-deriving PlayerSide from the now-nulled MapEventSide.
    /// </summary>
    public static MapEventParty FindMapEventParty(this MapEvent mapEvent, PartyBase party, out MapEventSide side)
    {
        foreach (var mapEventSide in mapEvent._sides)
        {
            if (mapEventSide == null) continue;

            foreach (var mapEventParty in mapEventSide.Parties)
            {
                if (mapEventParty?.Party == party)
                {
                    side = mapEventSide;
                    return mapEventParty;
                }
            }
        }

        side = null;
        return null;
    }

    /// <summary>
    /// The party's battle contribution rate from its own side's total, mirroring GetPlayerBattleContributionRate
    /// but without PartiesOnSide(PlayerSide) — safe once a teardown has nulled the party's MapEventSide.
    /// </summary>
    public static float GetPartyContributionRate(this MapEventSide side, MapEventParty mapEventParty)
    {
        if (side == null || mapEventParty == null) return 0f;

        int total = side.CalculateTotalContribution();
        return total == 0 ? 0f : (float)mapEventParty.ContributionToBattle / total;
    }

    public static MBReadOnlyList<MapEventParty> GetPlayerPartiesOnSide(this MapEvent mapEvent, BattleSideEnum battleSideEnum)
    {
        var playerParties = new MBReadOnlyList<MapEventParty>();
        foreach (var mapEventParty in mapEvent.PartiesOnSide(battleSideEnum))
        {
            if (mapEventParty.Party?.IsPlayerParty() == true)
            {
                playerParties.Add(mapEventParty);
            }
        }
        return playerParties;
    }
}
