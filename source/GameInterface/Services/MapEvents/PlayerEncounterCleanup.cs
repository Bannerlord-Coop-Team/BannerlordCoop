using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents.Extensions;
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
    void AfterMapEventDestroyed(
        MapEvent mapEvent,
        MobileParty party,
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

    public void AfterMapEventDestroyed(
        MapEvent mapEvent,
        MobileParty party,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation)
    {
        // FinishPostfix already holds the party on paths that call PlayerEncounter.Finish.
        if (EndDestroyedSimulationDefeat(mapEvent, party, deferredEncounter, deferredSimulation)) return;
        if (CloseStaleDestroyedEncounter(mapEvent, deferredEncounter)) return;

        ClearEngageOrder(party);
    }

    private bool EndDestroyedSimulationDefeat(
        MapEvent mapEvent,
        MobileParty party,
        PlayerEncounter deferredEncounter,
        BattleSimulation deferredSimulation)
    {
        var encounter = PlayerEncounter.Current;
        bool matchesDeferredSimulation = deferredEncounter != null &&
            ReferenceEquals(encounter, deferredEncounter) &&
            ReferenceEquals(encounter.BattleSimulation, deferredSimulation);
        bool playerWon = mapEvent.WinningSide == encounter?.PlayerSide;
        if (encounter?.EncounterState != PlayerEncounterState.End ||
            encounter.BattleSimulation == null ||
            (!matchesDeferredSimulation &&
                (playerWon || !encounter.ReferencesMapEvent(mapEvent))))
        {
            return false;
        }

        // The result's End still needs its battle to continue the raid or open the siege aftermath.
        if (encounter.KeepsStagedResultBattle())
            return false;

        if (PlayerCaptivity.IsCaptive)
        {
            PlayerEncounter.LeaveEncounter = true;
            encounter.BattleSimulation = null;
            Campaign.Current.PlayerEncounter = null;
            Campaign.Current.LocationEncounter = null;
            ShowCaptivityMenu();
            ClearEngageOrder(party);
            return true;
        }

        FinishUncapturedDefeat(encounter, party);
        return true;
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

    private bool CloseStaleDestroyedEncounter(MapEvent mapEvent, PlayerEncounter deferredEncounter)
    {
        if (PlayerCaptivity.IsCaptive)
            return false;

        var encounter = PlayerEncounter.Current;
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
