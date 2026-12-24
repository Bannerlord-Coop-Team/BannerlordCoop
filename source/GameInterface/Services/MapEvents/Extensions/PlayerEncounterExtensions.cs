using GameInterface.Services.MobileParties.Extensions;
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

    /// <summary>Checks whether the main party is attached to the battle the encounter refers to.</summary>
    internal static bool HasAttachedMainParty(this PlayerEncounter encounter, MapEvent mapEvent) =>
        mapEvent != null && MobileParty.MainParty?.MapEvent == mapEvent &&
        encounter?.GetBattleOrPlayerMapEvent() == mapEvent;

    /// <summary>
    /// The encounter's own map event, else the battle it faces, else the main party's battle.
    /// </summary>
    public static MapEvent GetBattleOrPlayerMapEvent(this PlayerEncounter playerEncounter) =>
        playerEncounter?._mapEvent ?? playerEncounter.GetEncounteredBattleOrNull() ?? MapEvent.PlayerMapEvent;

    /// <summary>Starts a new encounter in place of the current one, unless that one is already bound to <paramref name="battle"/>.</summary>
    internal static void ReplaceEncounterFor(MapEvent battle)
    {
        if (PlayerEncounter.Battle == battle) return;

        var current = PlayerEncounter.Current;
        if (current != null)
        {
            // Finish would otherwise finalize the stale encounter's battle.
            current._mapEvent = null;
            PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
        }

        PlayerEncounter.Start();
    }

    /// <summary>
    /// Whether this client already generated its own loot for the battle and shows it: a field battle's winner can leave the
    /// mission before the server concludes. The steps from victory to End only wait while a conversation or loot screen is open.
    /// </summary>
    internal static bool ShowsOwnBattleLoot(this PlayerEncounter encounter) =>
        encounter.EncounterState == PlayerEncounterState.PlayerVictory ||
        (encounter.IsBattleResultEncounter() && encounter.EncounterState != PlayerEncounterState.End);

    /// <summary>Whether the encounter is on a capture, release, loot or End step.</summary>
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
}
