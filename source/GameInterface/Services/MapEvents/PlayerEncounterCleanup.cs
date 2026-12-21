using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.SiegeEvents.Messages;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents;

/// <summary>Ends the client's encounter after a destroyed battle leaves the screen.</summary>
internal interface IPlayerEncounterCleanup
{
    /// <summary>
    /// Ends the destroyed battle encounter, opens captivity or holds the party as appropriate.
    /// The caller clears the party's map event side first.
    /// </summary>
    /// <param name="mapEvent">The destroyed battle.</param>
    /// <param name="party">The local player party.</param>
    /// <param name="encounter">The live player encounter, or null.</param>
    /// <param name="deferredEncounter">The encounter captured when cleanup was deferred, or null.</param>
    /// <param name="deferredSimulation">The simulation captured when cleanup was deferred, or null.</param>
    void EndDestroyedBattleEncounter(
        MapEvent mapEvent,
        MobileParty party,
        PlayerEncounter encounter,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation);
}

/// <inheritdoc cref="IPlayerEncounterCleanup"/>
internal sealed class PlayerEncounterCleanup : IPlayerEncounterCleanup
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerEncounterCleanup>();
    private readonly IMessageBroker messageBroker;

    public PlayerEncounterCleanup(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public void EndDestroyedBattleEncounter(
        MapEvent mapEvent,
        MobileParty party,
        PlayerEncounter encounter,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation)
    {
        // FinishPostfix holds the party on the Finish paths because the caller already cleared its map event side.
        if (EndDestroyedSimulationDefeat(mapEvent, party, encounter, deferredEncounter, deferredSimulation)) return;
        if (CloseStaleDestroyedEncounter(mapEvent, encounter, deferredEncounter)) return;

        ClearEngageOrder(party);
    }

    private bool EndDestroyedSimulationDefeat(
        MapEvent mapEvent,
        MobileParty party,
        PlayerEncounter encounter,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation)
    {
        if (!IsDestroyedSimulationDefeat(encounter, mapEvent, deferredEncounter, deferredSimulation))
            return false;

        if (PlayerCaptivity.IsCaptive)
            EndCapturedDefeat(encounter, party);
        else
            FinishUncapturedDefeat(encounter, party);

        return true;
    }

    internal static bool IsDestroyedSimulationDefeat(
        PlayerEncounter encounter,
        MapEvent mapEvent,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation)
    {
        if (encounter?.EncounterState != PlayerEncounterState.End || encounter.BattleSimulation == null)
            return false;

        bool matchesDeferredSimulation = ReferenceEquals(encounter, deferredEncounter) &&
            ReferenceEquals(encounter.BattleSimulation, deferredSimulation);
        if (!matchesDeferredSimulation)
        {
            bool lostThisBattle = mapEvent.WinningSide != encounter.PlayerSide && encounter.ReferencesMapEvent(mapEvent);
            if (!lostThisBattle)
                return false;
        }

        return !StagedBattleResultUpdatePatch.KeepsStagedResultBattle(encounter);
    }

    private void EndCapturedDefeat(PlayerEncounter encounter, MobileParty party)
    {
        PlayerEncounter.LeaveEncounter = true;
        encounter.BattleSimulation = null;
        Campaign.Current.PlayerEncounter = null;
        Campaign.Current.LocationEncounter = null;
        ShowCaptivityMenu();
        ClearEngageOrder(party);
    }

    private static void ShowCaptivityMenu()
    {
        var captorParty = PlayerCaptivity.CaptorParty;
        if (captorParty == null) return;

        var menuId = captorParty.IsSettlement ? "settlement_wait" : "prisoner_wait";
        if ((Game.Current?.GameStateManager?.ActiveState as MapState)?.AtMenu == true)
            GameMenu.SwitchToMenu(menuId);
        else
            GameMenu.ActivateGameMenu(menuId);
    }

    // Ends the encounter like native DoPlayerDefeat, otherwise the encounter menu's init starts a new battle against the same enemy.
    private void FinishUncapturedDefeat(PlayerEncounter encounter, MobileParty party)
    {
        var settlement = party.CurrentSettlement;
        // Finish must not finalize the destroyed battle again.
        encounter._mapEvent = null;
        encounter.BattleSimulation = null;
        PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);

        // DoPlayerDefeat also leaves the besieger camp, which the server only clears on a break siege request.
        if (party.BesiegerCamp != null)
            messageBroker.Publish(this, new BreakSiegeAttempted(party, finishLocalMenus: false));

        // A defender still inside gets its settlement encounter back, like native Leave.
        if (settlement != null)
            EncounterManager.StartSettlementEncounter(party, settlement);
    }

    private void ClearEngageOrder(MobileParty party)
    {
        if (party == null)
            return;

        party.SetMoveModeHold();
        messageBroker.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }

    private bool CloseStaleDestroyedEncounter(
        MapEvent mapEvent,
        PlayerEncounter encounter,
        PlayerEncounter deferredEncounter)
    {
        if (PlayerCaptivity.IsCaptive)
            return false;

        if (encounter == null)
        {
            ForceCloseCurrentEncounterMenu();
            return false;
        }

        if (!encounter.ReferencesMapEvent(mapEvent) && !ReferenceEquals(encounter, deferredEncounter))
            return false;

        if (encounter.IsBattleResultEncounter())
            return false;

        PlayerEncounter.LeaveEncounter = true;
        try
        {
            PlayerEncounter.Finish(true);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "[PvPEncounterClose] Deferred map event cleanup failed to finish stale encounter");
        }
        finally
        {
            Campaign.Current.PlayerEncounter = null;
        }

        ForceCloseCurrentEncounterMenu();
        return true;
    }

    private static void ForceCloseCurrentEncounterMenu()
    {
        try
        {
            GameMenu.ExitToLast();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "[PvPEncounterClose] Deferred map event cleanup failed to exit current menu");
        }

        if (Campaign.Current?.MapStateData != null)
            Campaign.Current.MapStateData.GameMenuId = null;
    }
}
