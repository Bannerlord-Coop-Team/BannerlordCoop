using GameInterface.Services.MobileParties.Extensions;
using System;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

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

    /// <summary>
    /// Whether a win in this encounter's battle gets the server's loot straight on the map, not from a simulation's exit or
    /// from the result flow of an attack on a settlement. Callers check the win or the result step themselves.
    /// </summary>
    internal static bool UsesMapLootFlow(this PlayerEncounter encounter)
    {
        if (encounter?._mapEvent is not MapEvent mapEvent) return false;
        // A simulation shows its loot on exit.
        if (encounter.BattleSimulation != null) return false;

        // PlayerSide can still be Defender for a raider, because every village visitor's encounter starts that way. So check
        // the winning side too.
        if (mapEvent.IsVillageHostileAction())
            return encounter.PlayerSide != BattleSideEnum.Attacker && mapEvent.WinningSide != BattleSideEnum.Attacker;

        return !mapEvent.IsSiegeAssault || encounter.PlayerSide != BattleSideEnum.Attacker;
    }

    /// <summary>Whether the player won the mission and waits for the server to end the battle and send the loot.</summary>
    internal static bool WaitsForWonLoot(this PlayerEncounter encounter)
    {
        // A win without a mission (bandits who surrender) has no result. It must not wait, because the server ends that
        // battle only when this encounter finishes.
        bool wonMission = encounter?._campaignBattleResult?.PlayerVictory == true;
        return wonMission && encounter.EncounterState == PlayerEncounterState.ApplyResults && encounter.UsesMapLootFlow();
    }

    /// <summary>
    /// Drops the win of a player who waits for the loot before their next fight in the same battle. A defeat or a retreat
    /// from that fight would otherwise count the old win again.
    /// </summary>
    /// <returns>Gives the win back, for a fight that did not start. Null if no win was dropped.</returns>
    internal static Action DiscardWonResult(this PlayerEncounter encounter)
    {
        if (!encounter.WaitsForWonLoot()) return null;

        var battle = encounter._mapEvent;
        var wonResult = encounter._campaignBattleResult;
        var wonState = battle.BattleState;
        encounter._campaignBattleResult = null;
        encounter.EncounterState = PlayerEncounterState.Wait;
        battle.ResetLocalBattleState();

        return () =>
        {
            if (PlayerEncounter.Current != encounter || encounter._mapEvent != battle) return;

            encounter._campaignBattleResult = wonResult;
            encounter.EncounterState = PlayerEncounterState.ApplyResults;
            // Not through the setter, which would give out the results again and report the win to the server.
            battle._battleState = wonState;
        };
    }

    /// <summary>
    /// The map event a surrender asks the server to resolve: the encounter's own, or the main party's when the
    /// encounter has not adopted it yet (vanilla's UpdateInternal and InitAux adopt MapEvent.PlayerMapEvent the
    /// same way; <see cref="EncounterMenuConditionRefresher"/> reruns that init when the event lands late).
    /// </summary>
    internal static MapEvent GetSurrenderMapEvent(this PlayerEncounter encounter)
        => encounter?._mapEvent ?? MapEvent.PlayerMapEvent;
}
