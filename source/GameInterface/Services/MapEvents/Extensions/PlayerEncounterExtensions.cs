using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.SiegeEvents.Patches;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Extensions;

public static class PlayerEncounterExtensions
{
    /// <summary>
    /// Checks if a client's current PlayerEncounter includes any other players.
    /// </summary>
    public static bool IsSoloEncounter(this PlayerEncounter playerEncounter)
    {
        if (playerEncounter._mapEvent == null) return false;

        foreach (var mapEventSide in playerEncounter._mapEvent._sides)
        {
            if (mapEventSide == null) continue;

            foreach (var mapEventParty in mapEventSide.Parties)
            {
                if (mapEventParty?.Party?.MobileParty == null) continue;

                if (mapEventParty.Party.MobileParty.IsPlayerParty()
                    && mapEventParty.Party.MobileParty != MobileParty.MainParty)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Null safe copy of native <see cref="PlayerEncounter.EncounteredBattle"/>, which throws while an encounter is
    /// still being set up and after it closes.
    /// </summary>
    public static MapEvent GetEncounteredBattleOrNull(this PlayerEncounter playerEncounter)
    {
        var party = playerEncounter?._encounteredParty;
        if (party == null) return null;
        if (party.MapEvent != null) return party.MapEvent;
        if (!party.IsSettlement) return null;

        return party.SiegeEvent?.BesiegerCamp?.LeaderParty?.MapEvent;
    }

    /// <summary>
    /// Checks if the encounter is attached to, simulating, or facing the given map event.
    /// </summary>
    public static bool ReferencesMapEvent(this PlayerEncounter playerEncounter, MapEvent mapEvent)
    {
        if (playerEncounter == null) return false;

        return playerEncounter._mapEvent == mapEvent ||
            playerEncounter.BattleSimulation?.MapEvent == mapEvent ||
            playerEncounter.GetEncounteredBattleOrNull() == mapEvent;
    }

    /// <summary>
    /// The encounter's own map event, else the battle it faces, else the main party's battle.
    /// </summary>
    public static MapEvent GetBattleOrPlayerMapEvent(this PlayerEncounter playerEncounter) =>
        playerEncounter?._mapEvent ?? playerEncounter.GetEncounteredBattleOrNull() ?? MapEvent.PlayerMapEvent;

    internal static bool IsBattleResultEncounter(this PlayerEncounter encounter)
    {
        switch (encounter.EncounterState)
        {
            case PlayerEncounterState.CaptureHeroes:
            case PlayerEncounterState.FreeHeroes:
            case PlayerEncounterState.LootParty:
            case PlayerEncounterState.LootInventory:
            case PlayerEncounterState.LootShips:
            case PlayerEncounterState.End:
                return true;
            default:
                return false;
        }
    }

    internal static bool KeepsStagedResultBattle(this PlayerEncounter encounter) =>
        IsStagedRaidSimulationResult(encounter) || SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter);

    private static bool IsStagedRaidSimulationResult(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        mapEvent.IsRaidHostileAction() &&
        encounter.BattleSimulation != null &&
        mapEvent.WinningSide == encounter.PlayerSide;
}
