using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.Settlements.Interfaces;

/// <summary>
/// Applies settlement entry/exit and player-encounter changes to the game. Callers are responsible
/// for marshalling onto the game thread (and, on the client, for the <c>AllowedThread</c> scope that
/// lets the patched action run as a replicated change). The server must NOT use an allowed thread so
/// the downstream changes the action triggers (recruitment, etc.) replicate normally.
/// </summary>
public interface ISettlementInterface : IGameAbstraction
{
    /// <summary>
    /// Applies a party entering a settlement.
    /// </summary>
    void PartyEnterSettlement(MobileParty party, Settlement settlement);

    /// <summary>
    /// Applies a party leaving a settlement.
    /// </summary>
    void PartyLeaveSettlement(MobileParty party);

    /// <summary>
    /// Starts the local player's encounter with a settlement.
    /// </summary>
    void StartSettlementEncounter(MobileParty party, Settlement settlement);

    /// <summary>Corrects both sides after replicated settlement entry made the visitor a defender.</summary>
    void SetEncounterSides(PlayerEncounter encounter, BattleSideEnum playerSide);

    /// <summary>Closes the local quest menu and asks the server to move the party out of the village.</summary>
    void LeaveQuestVillage();

    /// <summary>
    /// Ends the local player's settlement encounter, leaving the way <paramref name="leaveType"/> describes.
    /// </summary>
    void EndSettlementEncounter(SettlementLeaveType leaveType = SettlementLeaveType.Leave);

    /// <summary>
    /// Server-only: puts a party that just left a settlement at sea in its port and replicates the position.
    /// </summary>
    void PartySetSail(MobileParty party, Settlement settlement);

    /// <summary>
    /// Server-only: leaves the port settlement the party is in and sets sail in front of it, the way vanilla's Set sail option does.
    /// </summary>
    void PartyLeaveAndSetSail(MobileParty party);

    /// <summary>
    /// Server-only: puts a party ashore at a settlement's gate, anchors its fleet in the port and replicates the position.
    /// </summary>
    void PartyDisembark(MobileParty party, Settlement settlement);

    /// <summary>
    /// Server-only: sends the party's server position and sea state to clients, pulling an owner whose copy drifted back.
    /// </summary>
    void CorrectPartyPosition(MobileParty party);

    /// <summary>
    /// Server-only: updates a settlement's location population (hero/companion placement) after a
    /// party has entered it. No-op off the server.
    /// </summary>
    void OnPartyEnteredSettlement(Settlement settlement, MobileParty party);

    /// <summary>
    /// Server-only: updates a settlement's location population after a party has left it.
    /// </summary>
    void OnPartyLeftSettlement(MobileParty party);
}

internal class SettlementInterface : ISettlementInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<SettlementInterface>();

    private readonly SettlementPopulationTracker populationTracker;
    private readonly IMessageBroker messageBroker;

    public SettlementInterface(SettlementPopulationTracker populationTracker, IMessageBroker messageBroker)
    {
        this.populationTracker = populationTracker;
        this.messageBroker = messageBroker;
    }

    public void PartyEnterSettlement(MobileParty party, Settlement settlement)
    {
        // A besieger stays outside the settlement it besieges (vanilla's HandleEncounterForMobileParty skips
        // besiegers). A settlement-encounter round-trip that races the siege start would otherwise re-enter it,
        // and the garrison sally-out scan then reads the besieger as zero strength and sallies every check.
        if (party.BesiegedSettlement == settlement) return;

        bool wasAtSea = party.IsCurrentlyAtSea;
        EnterSettlementAction.ApplyForParty(party, settlement);

        // Publish the forced position after EnterSettlementAction, so it reaches clients after the docked anchor
        if (ModInformation.IsServer && party.IsCurrentlyAtSea != wasAtSea)
        {
            messageBroker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, isCurrentlyAtSea: party.IsCurrentlyAtSea));
        }
    }

    public void PartyLeaveSettlement(MobileParty party)
    {
        if (party.CurrentSettlement == null) return;

        LeaveSettlementAction.ApplyForParty(party);
    }

    public void StartSettlementEncounter(MobileParty party, Settlement settlement)
    {
        // Same invariant as PartyEnterSettlement: no settlement encounter for a party besieging this settlement.
        if (party.BesiegedSettlement == settlement) return;

        var settlementParty = settlement.Party;
        if (settlementParty == null)
        {
            // Settlement.Name dereferences Party, which is exactly what is null here - log the id instead.
            Logger.Error("Settlement {settlementId} did not have a party value", settlement.StringId);
            return;
        }

        if (PlayerEncounter.Current != null) return;

        PlayerEncounter.Start();
        var encounter = PlayerEncounter.Current;
        encounter.Init(party.Party, settlementParty, settlement);

        // Replicated entry makes SetupFields treat visitors as defenders. Only the retreat needs a correction on entry.
        // GetDefaultFaceIdle reads the encountered party's Owner only for defenders, and the retreat has no owning clan.
        if (settlement.SettlementComponent is RetirementSettlementComponent)
            SetEncounterSides(encounter, BattleSideEnum.Attacker);
    }

    public void SetEncounterSides(PlayerEncounter encounter, BattleSideEnum playerSide)
    {
        encounter.PlayerSide = playerSide;
        encounter.OpponentSide = playerSide.GetOppositeSide();
    }

    public void PartySetSail(MobileParty party, Settlement settlement)
    {
        party.SetSailAtPosition(settlement.PortPosition);
        party.SetMoveModeHold();

        // SetSailAtPosition writes the position directly, so push it and the sea state to clients
        messageBroker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, isCurrentlyAtSea: true));
    }

    public void PartyLeaveAndSetSail(MobileParty party)
    {
        var port = party.CurrentSettlement;
        if (port == null) return;

        PartyLeaveSettlement(party);
        PartySetSail(party, port);
    }

    public void PartyDisembark(MobileParty party, Settlement settlement)
    {
        // Same as PlayerTownVisitCampaignBehavior.game_menu_disembark_on_consequence
        party.DisembarkToPosition(settlement.GatePosition);
        party.Anchor.Settlement = settlement;

        messageBroker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, isCurrentlyAtSea: false));
    }

    public void CorrectPartyPosition(MobileParty party)
    {
        messageBroker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, isCurrentlyAtSea: party.IsCurrentlyAtSea));
    }

    // An attached party moves with its leader and a fighting party waits for battle teardown.
    internal static bool CanLeaveVillageThroughServer(MobileParty party) =>
        party.IsActive && party.CurrentSettlement != null && party.AttachedTo == null && party.MapEvent == null;

    public void LeaveQuestVillage()
    {
        var party = MobileParty.MainParty;
        if (!CanLeaveVillageThroughServer(party))
        {
            PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            return;
        }

        party.HoldAndPublish(messageBroker);
        // The menu can tick again after its quest is gone. Let the leave reply finish the encounter.
        GameMenu.ExitToLast();
        messageBroker.Publish(party, new EndSettlementEncounterAttempted(party));
    }

    public void EndSettlementEncounter(SettlementLeaveType leaveType = SettlementLeaveType.Leave)
    {
        var mainParty = MobileParty.MainParty;
        var mapEvent = PlayerEncounter.Battle;
        // Only an encounter that owns the raid must wait for server battle teardown.
        if (ModInformation.IsClient && mapEvent.IsLiveRaid())
            return;

        // Mirror the native leave consequence (game_menu_settlement_leave_on_consequence). The party must
        // be moved to the settlement gate (outside) BEFORE finishing — LeaveSettlementAction only clears
        // CurrentSettlement, it does not reposition. Without this the party is still on the settlement
        // when the encounter ends, so EncounterManager.HandleEncounterForMobileParty immediately re-fires
        // StartSettlementEncounter and the player is put right back in.
        // Fall back to the encounter settlement: after a co-op siege capture the party sits in a
        // settlement encounter without CurrentSettlement set, so it would otherwise leave from the
        // besieger-camp position instead of the gate.
        var leftSettlement = mainParty.CurrentSettlement ?? Settlement.CurrentSettlement;
        if (leftSettlement != null)
        {
            // Setting sail mirrors NavalTransitionCampaignBehavior.SetSail, which leaves from the port instead
            if (leaveType == SettlementLeaveType.SetSail)
                mainParty.SetSailAtPosition(leftSettlement.PortPosition);
            // The ferry leaves from the port at sea, which the server also moves the party to
            else if (leaveType == SettlementLeaveType.Ferry)
            {
                mainParty.Position = leftSettlement.PortPosition;
                mainParty.IsCurrentlyAtSea = true;
            }
            else if (leaveType == SettlementLeaveType.Disembark)
                mainParty.DisembarkToPosition(leftSettlement.GatePosition);
            else
                mainParty.Position = mainParty.IsCurrentlyAtSea ? leftSettlement.PortPosition : leftSettlement.GatePosition;
        }

        // ExitToLast returns to the map inside Finish. Hold first so the still-active target cannot
        // immediately start another encounter before Finish returns to this method.
        mainParty.SetMoveModeHold();

        try
        {
            if (PlayerEncounter.Current == null && mainParty.CurrentSettlement != null)
                PlayerEncounter.LeaveSettlement();

            PlayerEncounter.Finish(true);
        }
        finally
        {
            Campaign.Current.PlayerEncounter = null;
        }

        // Hold again because Finish calls LeaveSettlementAction, which resets party behavior and would
        // otherwise let the party walk straight back into the settlement.
        mainParty.SetMoveModeHold();

        Campaign.Current.SaveHandler?.SignalAutoSave();
    }

    public void OnPartyEnteredSettlement(Settlement settlement, MobileParty party)
        => populationTracker.OnPartyEnteredSettlement(settlement, party);

    public void OnPartyLeftSettlement(MobileParty party)
        => populationTracker.OnPartyLeftSettlement(party);
}
