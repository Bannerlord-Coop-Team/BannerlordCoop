using Common;
using Common.Logging;
using Common.Util;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.Settlements.Interfaces;
using GameInterface.Services.SiegeEvents.Handlers;
using GameInterface.Services.SiegeEvents.Patches;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using static TaleWorlds.CampaignSystem.Siege.SiegeEvent;

namespace GameInterface.Services.SiegeEvents.Interfaces;

public readonly struct PendingSiegeAftermathPrompt
{
    public MobileParty LeaderParty { get; }
    public Settlement Settlement { get; }
    public Clan PreviousOwnerClan { get; }

    public PendingSiegeAftermathPrompt(MobileParty leaderParty, Settlement settlement, Clan previousOwnerClan)
    {
        LeaderParty = leaderParty;
        Settlement = settlement;
        PreviousOwnerClan = previousOwnerClan;
    }
}

public enum SiegeTerminationRole
{
    None,
    AttackerLeader,
    AttackerMember,
    Defender,
}

/// <summary>
/// Applies siege entry and exit changes to the game. Callers are responsible for marshalling onto
/// the game thread (and, on the client, for the <c>AllowedThread</c> scope). The server must NOT use
/// an allowed thread so the siege object creation and camp writes replicate normally.
/// </summary>
public interface ISiegeEventInterface : IGameAbstraction
{
    /// <summary>
    /// Starts a siege of the settlement led by the given party. Server side.
    /// </summary>
    void StartSiegeEvent(MobileParty besiegerParty, Settlement settlement);

    /// <summary>
    /// Adds a party to the settlement's besieger camp. Server side.
    /// </summary>
    void JoinSiegeCamp(MobileParty party, Settlement settlement);

    /// <summary>
    /// Removes a party from its besieger camp; the siege ends when the last besieger leaves. Server side.
    /// </summary>
    void BreakSiege(MobileParty party);

    /// <summary>
    /// Removes only this party from its besieger camp without applying vanilla's attached-party cascade.
    /// Server side.
    /// </summary>
    void BreakSiegeForPartyOnly(MobileParty party);

    /// <summary>
    /// Runs the player-local part of starting a siege: close the encounter and open the siege menus.
    /// </summary>
    void StartLocalPlayerSiegePreparation();

    /// <summary>
    /// Runs the player-local part of joining an ongoing siege camp.
    /// </summary>
    void StartLocalPlayerJoinedSiege(Settlement settlement);

    /// <summary>
    /// Runs the player-local part of leaving a siege camp.
    /// </summary>
    void FinishLocalPlayerSiegeLeave();

    /// <summary>
    /// Runs the player-local leave cleanup when the replicated battle removal already cleared the
    /// derived siege state, using the captured settlement to refresh its visual.
    /// </summary>
    void FinishLocalPlayerSiegeLeave(Settlement settlement);

    /// <summary>
    /// Runs player-local leave cleanup with explicit control over whether an active encounter should
    /// force the party out of its settlement.
    /// </summary>
    void FinishLocalPlayerSiegeLeave(
        Settlement settlement,
        bool forcePlayerOutFromSettlement);

    /// <summary>
    /// Creates the local location encounter before a break-in settlement entry is applied.
    /// </summary>
    void PrepareLocalPlayerBreakIn(Settlement settlement);

    /// <summary>
    /// Resumes the local break-in debrief after the server-authoritative settlement entry reached this client.
    /// </summary>
    void ContinueLocalPlayerBreakIn(Settlement settlement);

    /// <summary>
    /// Applies a player's parked siege aftermath choice. Server side.
    /// </summary>
    void ApplySiegeAftermathChoice(MobileParty party, Settlement settlement, int aftermathType);

    /// <summary>Enters the leader of a pending capture after the server finalizes the battle.</summary>
    void EnterPendingCaptureLeader(MobileParty party, Settlement settlement);

    /// <summary>Enters the AI besiegers of a settlement that changed hands after the server finalizes the battle.</summary>
    void EnterAiCapturers(Settlement settlement, IFaction factionBeforeBattle, MobileParty[] besiegers);

    /// <summary>
    /// Returns a stable snapshot of valid server-owned aftermath prompts. Used to re-prompt a
    /// leader when that client enters the campaign after a reload or reconnect.
    /// </summary>
    PendingSiegeAftermathPrompt[] GetPendingSiegeAftermathPrompts();

    /// <summary>
    /// Opens the local defender's encounter prompt for a starting siege assault, when this player's
    /// party is inside the assaulted settlement.
    /// </summary>
    void PromptSiegeDefense(MobileParty attackerParty, Settlement settlement);

    /// <summary>
    /// Switches this player to the vanilla siege-preparation menu when its party is inside a
    /// settlement a siege just started against.
    /// </summary>
    void PromptSiegePreparation(MobileParty attackerParty, Settlement settlement);

    /// <summary>
    /// Frees this player from siege menus when the siege ended without a completed battle.
    /// </summary>
    void PromptSiegeEnded(
        Settlement settlement,
        bool besiegerDefeated,
        SiegeTerminationRole role,
        bool interruptedActiveAssault = false);

    /// <summary>
    /// [Game thread] Shows the main party the vanilla "no longer enemies" menu after the server's continuity check
    /// pulled it out of its own siege because it is no longer at war with <paramref name="faction"/>.
    /// </summary>
    void PromptSiegeLeftByDiplomacy(IFaction faction);

    /// <summary>
    /// Whether a rendered mission still owns the screen while an interrupted assault is unwinding.
    /// </summary>
    bool IsCampaignMissionActive { get; }

    /// <summary>
    /// Requests that the rendered mission end before interrupted-assault encounter cleanup continues.
    /// </summary>
    void EndCampaignMission();

    /// <summary>
    /// Seat a winning inside defender on the siege-defeated menu after the assault, which the replicated
    /// event teardown otherwise bypasses (the winner falls through to the settlement arrival menu).
    /// </summary>
    void PromptSiegeDefenderVictory(Settlement settlement);

    /// <summary>
    /// [Game thread] Rebuilds the local state the transferred host save doesn't carry for a
    /// reloaded player: the encounter (and siege menus) when its party is inside a settlement,
    /// or the player siege and its preparation menu when the party is besieging one — without
    /// which a rejoining besieger soft-locks at the camp with no menu.
    /// </summary>
    void RestoreReloadedPlayer();

    /// <summary>
    /// Establishes the besieging player's encounter for a starting wall assault by adopting the replicated
    /// assault map event. For the camp leader, an empty-defense assault, whether requested with Lead an assault
    /// or Send troops, resumes vanilla's assault_town path and resolves without a mission. Other assaults
    /// continue into the normal mission flow.
    /// </summary>
    void PromptSiegeAssault(MobileParty attackerParty, Settlement settlement);

    /// <summary>
    /// Binds a replicated sally-out or attack on the camp to each participating player's encounter.
    /// </summary>
    void PromptSiegeFieldBattle(MapEvent mapEvent);

    /// <summary>
    /// Records the aftermath the server applied so the local settlement-taken menus narrate it, and
    /// releases the capture-menu hold for the settlement (the choice is resolved).
    /// </summary>
    void SetLocalAftermathNarration(Settlement settlement, int aftermathType);

    /// <summary>
    /// Drops the local capture choice the server discarded without applying, so the leader's menus stop holding it.
    /// </summary>
    void ReleaseLocalAftermathChoice(Settlement settlement);

    /// <summary>
    /// Marks the settlement whose applied aftermath the local winning participant's menus need.
    /// This is separate from the leader-only choice/hold identity.
    /// </summary>
    /// <param name="wonSiege">The won siege map event, the only one whose encounter End routes to the aftermath.</param>
    void SetLocalAftermathNarrationContext(Settlement settlement, MapEvent wonSiege);

    /// <summary>
    /// Opens the settlement-taken choice menu when this client leads the parked aftermath and its
    /// own encounter flow hasn't opened it already. previousOwnerClan is the defeated owner the server snapshotted.
    /// </summary>
    void PromptLocalAftermathChoice(MobileParty leaderParty, Settlement settlement, Clan previousOwnerClan);

    /// <summary>
    /// Backstop that routes the capturing leader's stale post-capture siege-assault encounter (when the aftermath
    /// prompt transition missed) into the settlement-taken menu. Driven off the encounter menu, not the prompt.
    /// </summary>
    void RouteCapturedSettlementToAftermathMenu(Settlement settlement);

    /// <summary>
    /// Sends the local leader (to the Devastate/Pillage/Mercy choice) or army member (to the leader's aftermath) of a
    /// won siege to the settlement-taken menu once its post-battle steps end, like vanilla <c>PlayerEncounter.DoEnd</c>.
    /// Finishes the local encounter itself.
    /// </summary>
    /// <param name="endingMapEvent">The ending encounter's <c>_mapEvent</c>.</param>
    /// <returns>True when the local player led or was an army member of that siege and was routed.</returns>
    bool TryRouteToAftermath(MapEvent endingMapEvent);

    /// <summary>
    /// Builds/deploys a siege engine at a slot for one side, mirroring the map production popup.
    /// Server side; rejected while the siege is fighting an assault, matching the vanilla tick freeze.
    /// </summary>
    void DeploySiegeEngine(SiegeEvent siegeEvent, BattleSideEnum side, SiegeEngineType engineType, int index);

    /// <summary>
    /// Removes a deployed siege engine from its slot for one side. Server side; same assault gate.
    /// </summary>
    void RemoveDeployedSiegeEngine(SiegeEvent siegeEvent, BattleSideEnum side, int index, bool isRanged, bool moveToReserve);
}

internal class SiegeEventInterface : ISiegeEventInterface, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeEventInterface>();
    private readonly ISettlementInterface settlementInterface;
    private bool reloadRestorePending;
    private bool reloadRestoreSubscribed;
    private Settlement localAftermathChoiceSettlement;
    private Settlement localAftermathNarrationSettlement;
    // A won siege waiting for its encounter End to route this client to the settlement-taken menu. Kept apart
    // from the narration identity, which the applied-aftermath broadcast clears, often before that End.
    private MapEvent pendingAftermathSiege;
    private bool pendingAftermathAsArmyMember;

    public SiegeEventInterface(ISettlementInterface settlementInterface)
    {
        this.settlementInterface = settlementInterface;
    }

    public bool IsCampaignMissionActive =>
        TaleWorlds.MountAndBlade.MissionState.Current != null ||
        TaleWorlds.MountAndBlade.Mission.Current != null;

    public void EndCampaignMission()
    {
        var mission = TaleWorlds.MountAndBlade.Mission.Current ??
            TaleWorlds.MountAndBlade.MissionState.Current?.CurrentMission;
        mission?.EndMission();
    }

    public void StartSiegeEvent(MobileParty besiegerParty, Settlement settlement)
    {
        // Vanilla's besiege consequence calls PlayerEncounter.Finish() first, which leaves the settlement when the
        // besieger is inside it. In co-op that Finish runs only on the client (under AllowedThread), so its leave
        // never reaches the server - which then keeps the besieger marked inside, and vanilla's sally-out scan skips
        // parties with CurrentSettlement != null (reading our besieger as zero strength). Leave here to match vanilla.
        if (besiegerParty.CurrentSettlement != null)
        {
            LeaveSettlementAction.ApplyForParty(besiegerParty);
        }

        var previousSiege = settlement.SiegeEvent;
        try
        {
            Campaign.Current.SiegeEventManager.StartSiegeEvent(settlement, besiegerParty);
        }
        catch (Exception creationException)
        {
            var failedSiege = settlement.SiegeEvent;
            if (failedSiege != null && !ReferenceEquals(failedSiege, previousSiege))
            {
                try
                {
                    // Construction assigns the settlement before initializing the camp's engines.
                    failedSiege.FinalizeSiegeEvent();
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException("Failed to clear an interrupted siege", creationException, cleanupException);
                }
            }

            throw;
        }
    }

    public void JoinSiegeCamp(MobileParty party, Settlement settlement)
    {
        // Vanilla's join-siege consequence leaves the settlement before assigning the besieger camp.
        // The client repeats that transition under AllowedThread for its encounter/menu state, so the
        // authoritative copy has to leave here as well or it remains both inside and besieging.
        if (party.CurrentSettlement != null)
        {
            LeaveSettlementAction.ApplyForParty(party);
        }

        party.BesiegerCamp = settlement.SiegeEvent?.BesiegerCamp;
    }

    public void BreakSiege(MobileParty party)
    {
        party.BesiegerCamp = null;
    }

    public void BreakSiegeForPartyOnly(MobileParty party)
    {
        if (party?.BesiegerCamp == null) return;

        var attachedParties = party._attachedParties;
        party._attachedParties = new MBList<MobileParty>();
        try
        {
            party.BesiegerCamp = null;
        }
        finally
        {
            party._attachedParties = attachedParties;
        }
    }

    public void StartLocalPlayerSiegePreparation()
    {
        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.Finish();
        }

        PlayerSiege.StartPlayerSiege(BattleSideEnum.Attacker);
        PlayerSiege.StartSiegePreparation();
    }

    public void StartLocalPlayerJoinedSiege(Settlement settlement)
    {
        if (Hero.MainHero.CurrentSettlement != null)
        {
            PlayerEncounter.LeaveSettlement();
        }

        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.Finish();
        }

        PlayerSiege.StartPlayerSiege(BattleSideEnum.Attacker, isSimulation: false, settlement);
        PlayerSiege.StartSiegePreparation();
    }

    public void FinishLocalPlayerSiegeLeave()
        => FinishLocalPlayerSiegeLeave(null, forcePlayerOutFromSettlement: true);

    public void FinishLocalPlayerSiegeLeave(Settlement settlement)
        => FinishLocalPlayerSiegeLeave(settlement, forcePlayerOutFromSettlement: true);

    public void FinishLocalPlayerSiegeLeave(
        Settlement settlement,
        bool forcePlayerOutFromSettlement)
    {
        var party = MobileParty.MainParty;
        bool nativeDeactivationExpected =
            party?.BesiegerCamp?.SiegeEvent != null;
        if (settlement == null)
        {
            settlement = party?.BesiegerCamp?.SiegeEvent?.BesiegedSettlement ??
                party?.MapEvent?.MapEventSettlement;
        }

        if (party?.BesiegerCamp != null)
        {
            party.BesiegerCamp = null;
        }

        if (!nativeDeactivationExpected)
            DeactivateLocalPlayerSiege(settlement);

        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.Finish(forcePlayerOutFromSettlement);
        }
        else
        {
            GameMenu.ExitToLast();
            if (Campaign.Current.CurrentMenuContext == null)
                Campaign.Current.MapStateData.GameMenuId = null;
        }
    }

    public void PrepareLocalPlayerBreakIn(Settlement settlement)
    {
        PlayerEncounter.CreateLocationEncounter(settlement);
    }

    public void ContinueLocalPlayerBreakIn(Settlement settlement)
    {
        if (MobileParty.MainParty?.CurrentSettlement != settlement)
        {
            Logger.Error("Cannot continue the local break-in before the party enters {Settlement}", settlement?.StringId);
            return;
        }

        var behavior = Campaign.Current?.GetCampaignBehavior<EncounterGameMenuBehavior>();
        if (behavior == null)
        {
            Logger.Error("Cannot continue the local break-in because the encounter menu behavior is unavailable");
            return;
        }

        // Keep patches live so the nested encounter restart still waits for server approval.
        SiegeEntryFlowPatches.RunApprovedBreakInContinuation(
            () => behavior.break_in_debrief_continue_on_consequence(null));
    }

    public void ApplySiegeAftermathChoice(MobileParty party, Settlement settlement, int aftermathType)
    {
        if (!SiegeAftermathPatches.PendingAftermaths.TryGetValue(settlement, out var pending))
        {
            // Expected for a pick made after the server discarded the aftermath, before the release reached the client.
            Logger.Warning("No pending siege aftermath for {Settlement}", settlement.Name?.ToString());
            return;
        }

        // Validate before removing so a mismatched request cannot destroy the pending entry.
        if (pending.LeaderParty != party)
        {
            Logger.Error("Party {Party} is not the pending aftermath leader for {Settlement}", party.StringId, settlement.Name?.ToString());
            return;
        }

        if (!pending.MatchesCurrentCapture(settlement))
        {
            SiegeAftermathPatches.DiscardPending(settlement);
            Logger.Warning("Rejected stale siege aftermath choice for {Settlement}: the capture owner or capturer changed",
                settlement.Name?.ToString());
            return;
        }

        SiegeAftermathPatches.PendingAftermaths.TryRemove(settlement, out _);

        SiegeAftermathAction.ApplyAftermath(party, settlement, (SiegeAftermathAction.SiegeAftermath)aftermathType, pending.PreviousOwnerClan, pending.Contributions);
    }

    public void EnterPendingCaptureLeader(MobileParty party, Settlement settlement)
    {
        if (!SiegeAftermathPatches.PendingAftermaths.TryGetValue(settlement, out var pending) ||
            pending.LeaderParty != party || !pending.MatchesCurrentCapture(settlement))
        {
            Logger.Warning("Did not enter capture leader {Party} into {Settlement}: no matching pending aftermath",
                party.StringId, settlement.StringId);
            return;
        }

        // SiegeCompleted tries to enter before the battle detaches the capturer, so the entry patch refuses it.
        settlementInterface.PartyEnterSettlement(party, settlement);
    }

    public void EnterAiCapturers(Settlement settlement, IFaction factionBeforeBattle, MobileParty[] besiegers)
    {
        if (settlement.MapFaction == factionBeforeBattle) return;

        foreach (var party in besiegers)
        {
            if (!party.IsActive || party.IsPlayerParty()) continue;
            // Vanilla leaves the player's army to the player's own encounter
            if (party.Army != null && party.Army.Parties.Any(member => member.IsPlayerParty())) continue;

            // SiegeCompleted tries to enter before the battle detaches the capturers, so the entry patch refuses it.
            settlementInterface.PartyEnterSettlement(party, settlement);
        }
    }

    public PendingSiegeAftermathPrompt[] GetPendingSiegeAftermathPrompts()
    {
        return SiegeAftermathPatches.PendingAftermaths
            .Where(pair => pair.Value.MatchesCurrentCapture(pair.Key))
            .Select(pair => new PendingSiegeAftermathPrompt(pair.Value.LeaderParty, pair.Key, pair.Value.PreviousOwnerClan))
            .ToArray();
    }

    public void RestoreReloadedPlayer()
    {
        // The queued restore can land before the map state is active. GameThread.RunSafe executes inline
        // when called from the game thread, so using it as a retry recurses immediately. Arm one campaign-
        // tick listener instead; campaign ticks resume only after the map state becomes active.
        if (!(GameStateManager.Current?.ActiveState is TaleWorlds.CampaignSystem.GameState.MapState))
        {
            reloadRestorePending = true;
            if (!reloadRestoreSubscribed)
            {
                reloadRestoreSubscribed = true;
                CampaignEvents.TickEvent.AddNonSerializedListener(this, RetryReloadedPlayerRestore);
            }
            return;
        }

        ClearReloadedPlayerRestoreRetry();

        // A captive's party can still be in the town that holds it, and its captivity menu must stay open
        if (Hero.MainHero?.PartyBelongedToAsPrisoner != null) return;

        // Vanilla's generic-state menu ranks the besieger camp above settlement presence
        // (DefaultEncounterGameMenuModel.GetGenericStateMenu); the siege entry/join flows also
        // leave the settlement first, so the two states are mutually exclusive in practice.
        if (MobileParty.MainParty?.BesiegerCamp != null)
        {
            RestoreReloadedPlayerBesieging();
            return;
        }

        RestoreReloadedPlayerInSettlement();
    }

    private void RestoreReloadedPlayerBesieging()
    {
        var party = MobileParty.MainParty;
        var settlement = party.BesiegerCamp.SiegeEvent?.BesiegedSettlement;
        if (settlement?.Party == null) return;

        // The headless server's save carries no player-siege state for this hero: vanilla only
        // reopens the siege menu from its own save's menu id (MapStateData.GameMenuId) and derives
        // PlayerSiege from MainParty, so after the character switch nothing re-drives the map-side
        // siege activation or the menu. Re-run the live entry (see StartLocalPlayerSiegePreparation).
        using (new AllowedThread())
        {
            PlayerSiege.StartPlayerSiege(BattleSideEnum.Attacker, isSimulation: false, settlement);
        }

        if (party.MapEvent != null)
        {
            // A wall assault is still live: adopt the replicated event as the player encounter
            // (it seats the encounter menus) instead of parking on the preparation menu.
            if (party.MapEvent.IsSiegeAssault && settlement.Party.MapEvent == party.MapEvent)
            {
                PromptSiegeAssault(party, settlement);
            }
            else
            {
                Logger.Warning("Skipped the reloaded besieger's siege menu at {Settlement}: the party is in an unexpected map event", settlement.StringId);
            }
            return;
        }

        // The menu vanilla's generic-state model picks for a besieging main party.
        using (new AllowedThread())
        {
            if (Campaign.Current.CurrentMenuContext == null)
            {
                GameMenu.ActivateGameMenu("menu_siege_strategies");
            }
            else
            {
                GameMenu.SwitchToMenu("menu_siege_strategies");
            }
        }
    }

    private void RestoreReloadedPlayerInSettlement()
    {
        var settlement = MobileParty.MainParty?.CurrentSettlement;
        if (settlement?.Party == null) return;

        // The headless server's save carries no player encounter for this hero; without one the
        // per-tick generic state menu resolves to the wrong screens (the besieger menu during a
        // siege, the gates menu otherwise).
        if (PlayerEncounter.Current == null)
        {
            using (new AllowedThread())
            {
                PlayerEncounter.Start();
                PlayerEncounter.Current.Init(PartyBase.MainParty, settlement.Party, settlement);
            }
        }

        var siegeEvent = settlement.SiegeEvent;
        if (siegeEvent == null) return;

        // An assault is already live: adopt the defender encounter like the live prompt does.
        if (settlement.Party.MapEvent != null)
        {
            var assaultAttacker = siegeEvent.BesiegerCamp?.LeaderParty;
            if (assaultAttacker != null) PromptSiegeDefense(assaultAttacker, settlement);
            return;
        }

        if (siegeEvent.BesiegerCamp?.LeaderParty == null) return;

        // A campaign tick may already have parked us on the besieger menu (there was no waiting
        // encounter at that point); switch regardless — this is the vanilla inside-defender
        // preparation menu.
        using (new AllowedThread())
        {
            if (Campaign.Current.CurrentMenuContext == null)
            {
                GameMenu.ActivateGameMenu("encounter_interrupted_siege_preparations");
            }
            else
            {
                GameMenu.SwitchToMenu("encounter_interrupted_siege_preparations");
            }
        }
    }

    public void PromptSiegePreparation(MobileParty attackerParty, Settlement settlement)
    {
        // Vanilla switches an inside player via the wait-menu interrupt tick, which only runs while
        // campaign time flows; a co-op client parked at the static town menu never re-evaluates its
        // menu, so the replicated prompt drives the same switch.
        if (MobileParty.MainParty?.CurrentSettlement != settlement) return;
        if (settlement.SiegeEvent?.BesiegerCamp?.LeaderParty == null) return;

        // A location scene (tavern etc.) owns the screen; vanilla never delivers this interrupt
        // there because time freezes in scenes, so skip rather than fight the scene.
        if (TaleWorlds.MountAndBlade.MissionState.Current != null)
        {
            Logger.Information("Skipped the siege preparation prompt at {Settlement}: a mission is running", settlement.StringId);
            return;
        }

        // Vanilla's own wait-menu interrupt may already have switched us.
        var currentMenu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (currentMenu == "encounter_interrupted_siege_preparations" || currentMenu == "menu_siege_strategies") return;

        using (new AllowedThread())
        {
            if (currentMenu == null)
            {
                GameMenu.ActivateGameMenu("encounter_interrupted_siege_preparations");
            }
            else
            {
                GameMenu.SwitchToMenu("encounter_interrupted_siege_preparations");
            }
        }
    }

    public void PromptSiegeEnded(
        Settlement settlement,
        bool besiegerDefeated,
        SiegeTerminationRole role,
        bool interruptedActiveAssault = false)
    {
        if (role == SiegeTerminationRole.None || MobileParty.MainParty == null) return;

        var currentMenu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;

        using (new AllowedThread())
        {
            if (interruptedActiveAssault)
            {
                FinishInterruptedActiveAssault(settlement);
            }
            else
            {
                DeactivateLocalPlayerSiege(settlement);
            }

            if (role == SiegeTerminationRole.Defender)
            {
                bool isDefenderSiegeMenu = IsSiegePreparationMenu(currentMenu) ||
                                           currentMenu == "request_meeting_with_besiegers";
                if (MobileParty.MainParty.CurrentSettlement != settlement ||
                    (!interruptedActiveAssault && !isDefenderSiegeMenu))
                    return;

                SwitchOrActivateMenu(besiegerDefeated ? "siege_attacker_defeated" : "siege_attacker_left");
                return;
            }

            if (MobileParty.MainParty.BesiegerCamp != null)
                MobileParty.MainParty.BesiegerCamp = null;

            if (!interruptedActiveAssault && !IsSiegePreparationMenu(currentMenu)) return;

            if (role == SiegeTerminationRole.AttackerMember &&
                MobileParty.MainParty.Army != null &&
                MobileParty.MainParty.Army.LeaderParty != MobileParty.MainParty)
            {
                SwitchOrActivateMenu("army_wait");
                return;
            }

            if (!interruptedActiveAssault)
                GameMenu.ExitToLast();
        }
    }

    public void PromptSiegeLeftByDiplomacy(IFaction faction)
    {
        // The menu's text names the faction vanilla's own continuity check would have recorded here.
        Campaign.Current.GetCampaignBehavior<PartyDiplomaticHandlerCampaignBehavior>()
            ._lastFactionMadePeaceWithCausedPlayerToLeaveEvent = faction;

        using (new AllowedThread())
        {
            SwitchOrActivateMenu("hostile_action_end_by_peace");
        }
    }

    private static void FinishInterruptedActiveAssault(Settlement settlement)
    {
        var party = MobileParty.MainParty;
        if (party?.Party?._mapEventSide != null)
            party.Party._mapEventSide = null;

        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.LeaveEncounter = true;
            try
            {
                PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to finish the interrupted siege encounter at {Settlement}", settlement?.StringId);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
            }
        }
        else
        {
            GameMenu.ExitToLast();
            if (Campaign.Current.CurrentMenuContext == null)
                Campaign.Current.MapStateData.GameMenuId = null;
        }

        if (party?.BesiegerCamp != null)
            party.BesiegerCamp = null;

        DeactivateLocalPlayerSiege(settlement);
    }

    private static void SwitchOrActivateMenu(string menuId)
    {
        if (Campaign.Current.CurrentMenuContext == null)
        {
            GameMenu.ActivateGameMenu(menuId);
        }
        else
        {
            GameMenu.SwitchToMenu(menuId);
        }
    }

    private static bool IsSiegePreparationMenu(string menuId)
        => menuId == "encounter_interrupted_siege_preparations" ||
           menuId == "menu_siege_strategies" ||
           menuId == "continue_siege_after_attack" ||
           menuId == "join_siege_event";

    private static void DeactivateLocalPlayerSiege(Settlement settlement)
    {
        settlement?.Party?.SetVisualAsDirty();

        var mapState = Game.Current?.GameStateManager?.GameStates
            .FirstOrDefault(state => state is TaleWorlds.CampaignSystem.GameState.MapState)
            as TaleWorlds.CampaignSystem.GameState.MapState;
        mapState?.OnPlayerSiegeDeactivated();
    }

    public void PromptSiegeDefenderVictory(Settlement settlement)
    {
        if (settlement == null || MobileParty.MainParty == null) return;

        using (new AllowedThread())
        {
            // The player joined the defense locally (PlayerSiege); clear its siege map state so the camera
            // and visuals release with the menu.
            if (PlayerSiege.PlayerSiegeEvent != null && PlayerSiege.BesiegedSettlement == settlement)
            {
                PlayerSiege.FinalizePlayerSiege();
            }

            // Finish the stale pre-assault siege encounter whose map event the server already destroyed.
            if (PlayerEncounter.Current != null)
            {
                if (MobileParty.MainParty.Party._mapEventSide != null)
                    MobileParty.MainParty.Party._mapEventSide = null;
                PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            }

            // The server holds this defender inside the settlement; reconcile the local copy (which the assault
            // may have left outside) so siege_attacker_defeated's "Return to {SETTLEMENT}" resolves. AllowedThread
            // keeps the enter local, not round-tripped.
            if (MobileParty.MainParty.CurrentSettlement != settlement)
            {
                EnterSettlementAction.ApplyForParty(MobileParty.MainParty, settlement);
            }
            // Vanilla StartSettlementEncounter's main party branch, run here because the co-op prefix would send it
            // to the server, and the late approval would reopen the town menu over siege_attacker_defeated.
            PlayerEncounter.Start();
            PlayerEncounter.Current.Init(MobileParty.MainParty.Party, settlement.Party, settlement);

            if (Campaign.Current?.CurrentMenuContext != null)
            {
                GameMenu.SwitchToMenu("siege_attacker_defeated");
            }
            else
            {
                GameMenu.ActivateGameMenu("siege_attacker_defeated");
            }
        }
    }

    public void PromptSiegeDefense(MobileParty attackerParty, Settlement settlement)
    {
        // Mirrors the defender branch of vanilla EncounterManager.StartSettlementEncounter, which never
        // runs on this machine because the attacker party is not controlled here.
        if (MobileParty.MainParty?.CurrentSettlement != settlement) return;

        var mapEvent = attackerParty.MapEvent;
        if (mapEvent == null) return;

        if (PartyBase.MainParty.MapEventSide != mapEvent.DefenderSide)
        {
            if (!mapEvent.CanPartyJoinBattle(PartyBase.MainParty, settlement.BattleSide))
            {
                // Vanilla kicks a non-joinable defender out of the settlement. Runs outside AllowedThread so
                // the leave routes through the normal co-op settlement-exit flow and replicates.
                LeaveSettlementAction.ApplyForParty(MobileParty.MainParty);
            }
            else
            {
                Logger.Warning("Skipped the siege defense prompt at {Settlement}: the authoritative defender assignment is missing", settlement.StringId);
            }
            return;
        }

        using (new AllowedThread())
        {
            if (PlayerEncounter.Current != null)
            {
                PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            }

            PlayerEncounter.Start();
            PlayerEncounter.Current.Init(attackerParty.Party, settlement.Party, settlement);
        }
    }

    public void PromptSiegeAssault(MobileParty attackerParty, Settlement settlement)
    {
        // The besieging player adopts the already-replicated assault map event as its player encounter. Mirrors
        // the attacker branch of vanilla StartSettlementEncounter, which never runs here because the server
        // created and replicated the event.
        if (MobileParty.MainParty?.BesiegedSettlement != settlement) return;

        var mapEvent = settlement.Party?.MapEvent;
        if (mapEvent == null || !mapEvent.IsSiegeAssault) return;
        if (!AdoptMainPartyBattleAsEncounter(mapEvent)) return;

        // assault_town's on-init runs vanilla's attack consequence, which wins an empty-defense assault without a mission.
        bool leadsEmptyDefenseAssault = mapEvent.AttackerSide.LeaderParty == MobileParty.MainParty?.Party &&
            mapEvent.IsRunningSiegeAssault() &&
            mapEvent.HasEmptySiegeSide(settlement.SiegeEvent, BattleSideEnum.Defender);
        SwitchOrActivateMenu(leadsEmptyDefenseAssault ? "assault_town" : "encounter");
    }

    public void PromptSiegeFieldBattle(MapEvent mapEvent)
    {
        if (MobileParty.MainParty?.MapEvent != mapEvent) return;
        bool attacksCamp = mapEvent.Component is SiegeOutsideEventComponent;
        if (!mapEvent.IsSallyOut && !attacksCamp) return;

        if (BindsOwnEncounter(mapEvent, MobileParty.MainParty.Party)) return;

        if (AdoptMainPartyBattleAsEncounter(mapEvent))
            SwitchOrActivateMenu("encounter");
    }

    // A native StartBattle binds its own encounter. The server starts attacks on a player's camp.
    private static bool BindsOwnEncounter(MapEvent mapEvent, PartyBase mainParty)
    {
        if (mapEvent.AttackerSide.LeaderParty != mainParty) return false;
        if (mapEvent.Component is not SiegeOutsideEventComponent) return true;
        return !mapEvent.DefenderSide.Parties.Any(p => p.Party.MobileParty.IsPlayerParty());
    }

    // Binds the main party's replicated battle as its PlayerEncounter. Returns true only for a new bind, so callers
    // open a menu once and an already-bound encounter keeps its menu.
    private bool AdoptMainPartyBattleAsEncounter(MapEvent mapEvent)
    {
        if (MobileParty.MainParty?.MapEvent != mapEvent) return false;
        if (PlayerEncounter.Battle == mapEvent) return false;

        // A replicated battle gives the main party a MapEvent but no PlayerEncounter, and vanilla ignores map input until one is bound.
        using (new AllowedThread())
        {
            PlayerEncounterExtensions.ReplaceEncounterFor(mapEvent);
            // Parameterless Init binds MainParty.MapEvent, which is mapEvent per the guard above. The 3-arg Init
            // skips that bind when the main party is the attacker or defender passed to it.
            PlayerEncounter.Init();
        }

        return true;
    }

    public void PromptLocalAftermathChoice(MobileParty leaderParty, Settlement settlement, Clan previousOwnerClan)
    {
        // Identity-stable check: the network-resolved leaderParty can be a divergent instance after a host's
        // post-mission party resync, so a reference compare would silently drop the real local leader.
        if (leaderParty?.LeaderHero != Hero.MainHero) return;

        // This client is both the choice owner and a local narration participant. Keep the identities
        // separate: non-leader participants need narration too, but only the leader owns the menu hold.
        localAftermathChoiceSettlement = settlement;
        localAftermathNarrationSettlement = settlement;

        // Hold the aftermath menu open until the player picks (see SiegeCaptureMenuHoldPatch): a co-op
        // client can't pause, so its encounter would otherwise roll the choice menu out to the town menu.
        SiegeCaptureMenuHoldPatch.HoldFor(settlement, previousOwnerClan);

        // The prompt precedes map-event teardown. Let the mission or simulation scoreboard and the loot steps
        // finish before replacing the encounter menu, otherwise the menu reopens or the loot is dropped.
        if (SiegeCaptureTransitionRetryHandler.IsBattleStillResolving())
        {
            var encounter = PlayerEncounter.Current;
            if (SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter) &&
                encounter._mapEvent.MapEventSettlement == settlement)
            {
                // The replicated destroy can arrive before the client dispatches OnMapEventEnded.
                SetLocalAftermathNarrationContext(settlement, encounter._mapEvent);
            }

            Logger.Information("Parked the capture aftermath menu for {Settlement} until the battle finishes resolving", settlement.StringId);
            SiegeCaptureTransitionRetryHandler.Arm(leaderParty, settlement);
            return;
        }

        var currentMenu = Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId;
        if (currentMenu != null && (currentMenu.StartsWith("menu_settlement_taken") || currentMenu == "siege_aftermath_contextual_summary")) return;

        SwitchLocalPartyToSettlementTaken(settlement);
    }

    public bool TryRouteToAftermath(MapEvent endingMapEvent)
    {
        // Consumed by the next encounter End, routed or not. Only the won siege's own End routes, like vanilla
        // DoEnd keying off its _mapEvent, otherwise a value left by a skipped End would route a later battle,
        // even a later one at the same settlement.
        var wonSiege = pendingAftermathSiege;
        var asArmyMember = pendingAftermathAsArmyMember;
        pendingAftermathSiege = null;
        pendingAftermathAsArmyMember = false;
        if (wonSiege == null || wonSiege != endingMapEvent) return false;

        // Only the leader holds the choice the server prompted it for; any other non-member participant just finishes.
        var settlement = wonSiege.MapEventSettlement;
        var asLeader = SiegeCaptureMenuHoldPatch.IsHeld(settlement);
        if (!asLeader && !asArmyMember) return false;

        SwitchLocalPartyToSettlementTaken(settlement, asArmyMember: !asLeader);
        return true;
    }

    // The client's OnMapEventEnded prefix sets _wasPlayerArmyMember before the narration context for a won siege;
    // a choice settlement means this player leads and gets the choice menu instead.
    internal static bool IsArmyMemberAftermath(Settlement narrationSettlement, Settlement choiceSettlement, bool wasPlayerArmyMember) =>
        narrationSettlement != null && choiceSettlement == null && wasPlayerArmyMember;

    // Client-local capture-aftermath transition: finish the stale pre-mission siege encounter and open the
    // settlement-taken menu. Shared by the aftermath-choice prompt and the encounter-menu backstop that catches
    // a missed prompt transition. The local player is the capturing leader, so besiegerParty is MainParty. An army
    // member (asArmyMember) is routed from its encounter End.
    private void SwitchLocalPartyToSettlementTaken(Settlement settlement, bool asArmyMember = false)
    {
        Logger.Information("Opening the capture aftermath menu for {Settlement}", settlement.StringId);

        // menu_settlement_taken_on_init routes on _besiegerParty == MainParty to reach the leader submenu that
        // carries Devastate/Pillage/Mercy; set the fields the client's OnMapEventEnded prefix would have set.
        // An army member keeps the prefix's _besiegerParty (the leader) and lands on the member narration.
        var aftermathBehavior = Campaign.Current?.GetCampaignBehavior<SiegeAftermathCampaignBehavior>();
        if (aftermathBehavior != null && !asArmyMember)
        {
            aftermathBehavior._besiegerParty = MobileParty.MainParty;
            // A vassal's capture already belongs to the ruler, so prefer the defeated owner the server snapshotted, then
            // whatever the client's OnMapEventEnded prefix left; vanilla's consequence text reads the clan's Leader.
            aftermathBehavior._prevSettlementOwnerClan = SiegeCaptureMenuHoldPatch.GetHeldPreviousOwner(settlement)
                ?? aftermathBehavior._prevSettlementOwnerClan
                ?? settlement.OwnerClan;
            aftermathBehavior._wasPlayerArmyMember = false;
            aftermathBehavior._settlementProsperityCache = -1f;
        }

        using (new AllowedThread())
        {
            // Auto-resolve drops PlayerEncounter before the event teardown arrives; detach so settlement entry can run.
            if (MobileParty.MainParty.Party._mapEventSide != null)
                MobileParty.MainParty.Party._mapEventSide = null;

            // Finish the stale pre-mission siege encounter whose map event the server already ended.
            if (PlayerEncounter.Current != null)
            {
                PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            }

            // An army member only needs the menu: its narration reads the leader's CurrentSettlement and Continue
            // just exits, so no encounter is started for it.
            if (!asArmyMember)
            {
                if (MobileParty.MainParty.CurrentSettlement != settlement)
                {
                    EnterSettlementAction.ApplyForParty(MobileParty.MainParty, settlement);
                }
                EncounterManager.StartSettlementEncounter(MobileParty.MainParty, settlement);
            }

            if (Campaign.Current?.CurrentMenuContext != null)
            {
                GameMenu.SwitchToMenu("menu_settlement_taken");
            }
            else
            {
                GameMenu.ActivateGameMenu("menu_settlement_taken");
            }
        }
    }

    public void RouteCapturedSettlementToAftermathMenu(Settlement settlement)
    {
        if (settlement == null) return;

        // Backstop for a capturing leader whose prompt transition missed, e.g. the map rebuilding the stale encounter
        // menu after the loot screen. Runs off that observable stuck menu, whatever made the prompt path fail.
        localAftermathChoiceSettlement = settlement;
        pendingAftermathSiege = null;
        pendingAftermathAsArmyMember = false;
        SiegeCaptureMenuHoldPatch.HoldFor(settlement);
        SwitchLocalPartyToSettlementTaken(settlement);
    }

    public void SetLocalAftermathNarration(Settlement settlement, int aftermathType)
    {
        // The choice is resolved (ours, or the server auto-applied a stale one); without this release a
        // client whose pick never happened keeps bouncing its town menu back to menu_settlement_taken.
        ReleaseLocalAftermathChoice(settlement);

        var matchesLocalNarration = localAftermathNarrationSettlement == settlement;
        if (matchesLocalNarration)
        {
            localAftermathNarrationSettlement = null;
        }

        // Ignore another settlement's broadcast. The participant-bound identity remains valid throughout
        // the settlement-taken flow, including the short transition where Settlement.CurrentSettlement is null.
        if (!matchesLocalNarration) return;

        var behavior = Campaign.Current?.GetCampaignBehavior<SiegeAftermathCampaignBehavior>();
        if (behavior == null) return;

        behavior._playerEncounterAftermath = (SiegeAftermathAction.SiegeAftermath)aftermathType;

        // The settlement-taken menus read the field once in on_init and never re-tick, so if that menu
        // is already open when the server's pick lands, re-enter it to re-render the narration.
        var currentMenu = Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId;
        if (currentMenu != null && currentMenu.StartsWith("menu_settlement_taken"))
        {
            using (new AllowedThread())
            {
                GameMenu.SwitchToMenu("menu_settlement_taken");
            }
        }
    }

    public void ReleaseLocalAftermathChoice(Settlement settlement)
    {
        if (localAftermathChoiceSettlement == settlement)
        {
            localAftermathChoiceSettlement = null;
        }

        // A parked retry and the encounter End route both key off the hold, so releasing it drops them too.
        SiegeCaptureMenuHoldPatch.Release(settlement);
    }

    public void SetLocalAftermathNarrationContext(Settlement settlement, MapEvent wonSiege)
    {
        localAftermathNarrationSettlement = settlement;

        // Decide the army-member route now, while the prefix's fields are fresh; the leader's pick can be applied
        // (and clear the narration identity) before this member's encounter reaches End.
        var aftermathBehavior = Campaign.Current?.GetCampaignBehavior<SiegeAftermathCampaignBehavior>();
        pendingAftermathSiege = wonSiege;
        pendingAftermathAsArmyMember =
            IsArmyMemberAftermath(settlement, localAftermathChoiceSettlement, aftermathBehavior?._wasPlayerArmyMember == true);
    }

    internal bool HasLocalAftermathNarrationContext(Settlement settlement)
    {
        return localAftermathNarrationSettlement == settlement;
    }

    private void RetryReloadedPlayerRestore(float dt)
    {
        if (!reloadRestorePending) return;
        if (!(GameStateManager.Current?.ActiveState is TaleWorlds.CampaignSystem.GameState.MapState)) return;

        ClearReloadedPlayerRestoreRetry();
        RestoreReloadedPlayer();
    }

    private void ClearReloadedPlayerRestoreRetry()
    {
        reloadRestorePending = false;
        if (!reloadRestoreSubscribed) return;

        reloadRestoreSubscribed = false;
        CampaignEvents.TickEvent.ClearListeners(this);
    }

    public void Dispose()
    {
        ClearReloadedPlayerRestoreRetry();
        SiegeCaptureMenuHoldPatch.Release(localAftermathChoiceSettlement);
        localAftermathChoiceSettlement = null;
        localAftermathNarrationSettlement = null;
        pendingAftermathSiege = null;
        pendingAftermathAsArmyMember = false;
    }

    public void DeploySiegeEngine(SiegeEvent siegeEvent, BattleSideEnum side, SiegeEngineType engineType, int index)
    {
        if (IsSiegeFightingAssault(siegeEvent))
        {
            Logger.Error("Rejecting siege engine deploy during an active assault of {Settlement}", siegeEvent.BesiegedSettlement?.Name?.ToString());
            return;
        }

        // Mirrors MapSiegeProductionVM.OnPossibleMachineSelection: reuse a matching reserved engine,
        // else start a new construction, and hand the side to the player-driven Custom strategy.
        var siegeEventSide = siegeEvent.GetSiegeEventSide(side);
        var progress = siegeEventSide.SiegeEngines.ReservedSiegeEngines.FirstOrDefault(engine => engine.SiegeEngine == engineType);
        if (progress == null)
        {
            float hitPoints = Campaign.Current.Models.SiegeEventModel.GetSiegeEngineHitPoints(siegeEvent, engineType, side);
            progress = new SiegeEngineConstructionProgress(engineType, 0f, hitPoints);
        }

        if (siegeEventSide.SiegeStrategy != DefaultSiegeStrategies.Custom)
        {
            siegeEventSide.SetSiegeStrategy(DefaultSiegeStrategies.Custom);
        }

        siegeEventSide.SiegeEngines.DeploySiegeEngineAtIndex(progress, index);
        siegeEvent.BesiegedSettlement.Party.SetVisualAsDirty();
    }

    public void RemoveDeployedSiegeEngine(SiegeEvent siegeEvent, BattleSideEnum side, int index, bool isRanged, bool moveToReserve)
    {
        if (IsSiegeFightingAssault(siegeEvent))
        {
            Logger.Error("Rejecting siege engine removal during an active assault of {Settlement}", siegeEvent.BesiegedSettlement?.Name?.ToString());
            return;
        }

        siegeEvent.GetSiegeEventSide(side).SiegeEngines.RemoveDeployedSiegeEngine(index, isRanged, moveToReserve);
        siegeEvent.BesiegedSettlement.Party.SetVisualAsDirty();
    }

    // Vanilla freezes the whole siege container while either leader party fights (SiegeEvent.Tick's
    // MapEvent gate); a request mutating it mid-assault would reorder the deployed list under the
    // host's positional end-of-mission engine report.
    private static bool IsSiegeFightingAssault(SiegeEvent siegeEvent)
    {
        return siegeEvent.BesiegerCamp?.LeaderParty?.MapEvent != null
            || siegeEvent.BesiegedSettlement?.Party?.MapEvent != null;
    }
}
