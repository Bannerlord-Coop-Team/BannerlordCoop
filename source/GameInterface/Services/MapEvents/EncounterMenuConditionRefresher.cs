using Common;
using GameInterface.Services.MapEvents.Extensions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.MapEvents;

public interface IEncounterMenuConditionRefresher
{
    void RefreshForMapEvent(MapEvent mapEvent);
    void RefreshForRoster(TroopRoster roster);
    /// <summary>Enters the battle menu again if it is open on the map for this battle, because its text is only set on entry.</summary>
    void ReopenBattleMenu(MapEvent mapEvent);
}

internal class EncounterMenuConditionRefresher : IEncounterMenuConditionRefresher
{
    public void RefreshForMapEvent(MapEvent mapEvent)
    {
        if (ModInformation.IsServer || mapEvent == null)
            return;

        var encounter = PlayerEncounter.Current;
        var menuContext = Campaign.Current?.CurrentMenuContext;
        var menuId = menuContext?.GameMenu?.StringId;
        // VillageHostileActionJoinEncounterPatch holds the join menu until the server add gives the party a side.
        var villageJoinerAttached = menuId == "join_encounter" && mapEvent.IsVillageHostileAction() &&
            encounter.HasAttachedMainParty(mapEvent);
        if (villageJoinerAttached)
        {
            GameMenu.SwitchToMenu("encounter");
            return;
        }

        if (menuId != "encounter")
        {
            // The attach can land while the joiner is still in join_encounter, where the menu re-init below never runs.
            AdoptJoinedFieldBattleIfNeeded(mapEvent, encounter);
            return;
        }

        // The encounter can hold the event before the main party's own attach lands (and the other way round).
        if (MobileParty.MainParty?.MapEvent != mapEvent && encounter?._mapEvent != mapEvent)
            return;

        if (mapEvent.IsLiveRaid() && !mapEvent.HasWinner &&
            encounter?._mapEvent == mapEvent && MobileParty.MainParty?.Party.MapEventSide == mapEvent.AttackerSide &&
            mapEvent.DefenderSide.TroopCount == 0 && mapEvent.MapEventSettlement?.Militia == 0f &&
            Game.Current?.GameStateManager.ActiveState is MapState { MapConversationActive: false })
        {
            // Surrender can arrive after encounter init; wait for both defender and militia replay.
            if (PlayerEncounter.InsideSettlement)
                PlayerEncounter.LeaveSettlement();
            GameMenu.ActivateGameMenu("raiding_village");
            return;
        }

        if (IsMissingMainPartyBattle(mapEvent, encounter))
        {
            // The menu opened before the server's membership arrived, and its option conditions need PlayerEncounter.Battle.
            // Re-entering runs vanilla's game_menu_encounter_on_init, which adopts MainParty.MapEvent through PlayerEncounter.Init().
            GameMenu.SwitchToMenu("encounter");
            return;
        }

        RebuildMenuOptions(menuContext);
    }

    // Rebuilds the visible option list, because a condition refresh alone never shows an option hidden at build time.
    private static void RebuildMenuOptions(MenuContext menuContext)
    {
        // An unbound menu builds its options fresh when its view binds, and RefreshMenuOptions needs a handler.
        if (menuContext.Handler == null)
        {
            Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menuContext);
            return;
        }

        Campaign.Current.GameMenuManager.RefreshMenuOptions(menuContext);
    }

    private static void AdoptJoinedFieldBattleIfNeeded(MapEvent mapEvent, PlayerEncounter encounter)
    {
        if (!IsMissingMainPartyBattle(mapEvent, encounter))
            return;

        if (!encounter.IsJoinedBattle)
            return;

        // Siege joins waiting in join_siege_event resume through the scoped deferral on the involved-party snapshot.
        if (!mapEvent.IsFieldBattle)
            return;

        // Live logs show join_encounter with no encounterBattleId after the client AddPartyInternal interception
        // clears MainParty.MapEventSide; NetworkAddBattleParty is the authoritative add that follows.
        encounter._mapEvent = mapEvent;
    }

    internal static bool IsMissingMainPartyBattle(MapEvent mapEvent, PlayerEncounter encounter)
        => encounter != null &&
           encounter._mapEvent == null &&
           MobileParty.MainParty?.MapEvent == mapEvent;

    public void RefreshForRoster(TroopRoster roster)
    {
        var party = roster?.OwnerParty;
        var mapEvent = party?.MapEvent;
        if (mapEvent == null && party?.MobileParty?.PartyComponent is MilitiaPartyComponent militia)
            mapEvent = militia.Settlement?.Party.MapEvent;
        RefreshForMapEvent(mapEvent);
    }

    public void ReopenBattleMenu(MapEvent mapEvent)
    {
        var map = Game.Current?.GameStateManager?.ActiveState as MapState;
        if (IsBattleMenuOpen(mapEvent, PlayerEncounter.Battle, map != null, map?.MenuContext?.GameMenu?.StringId))
            GameMenu.SwitchToMenu("encounter");
    }

    internal static bool IsBattleMenuOpen(MapEvent mapEvent, MapEvent encounteredBattle, bool isMapActive, string menuId)
        => isMapActive && encounteredBattle == mapEvent && menuId == "encounter";
}
