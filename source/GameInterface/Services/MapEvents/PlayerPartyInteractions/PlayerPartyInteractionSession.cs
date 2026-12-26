using GameInterface.Services.Clans.Data;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.TroopRosters.Data;
using LiteNetLib;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal sealed class PlayerPartyInteractionSession
{
    public string SessionId { get; }
    public string InitiatorPartyId { get; }
    public string ResponderPartyId { get; }
    public string InitiatorName { get; }
    public string ResponderName { get; }
    public NetPeer InitiatorPeer { get; }
    public NetPeer ResponderPeer { get; set; }
    public bool IsHostile { get; }
    public PlayerPartyInteractionVassalUnavailableReason VassalUnavailableReason { get; set; }
    public ClanJoinUnavailableReason ClanJoinUnavailableReason { get; set; }
    public ClanJoinUnavailableReason PatrilinealMarriageUnavailableReason { get; set; }
    public ClanJoinUnavailableReason MatrilinealMarriageUnavailableReason { get; set; }
    public PlayerPartyInteractionMercenaryUnavailableReason MercenaryUnavailableReason { get; set; }
    public int MercenaryAwardMultiplier { get; set; }
    public PlayerPartyInteractionProposal Proposal { get; set; }
    public bool HostileDemandConfirmed { get; set; }
    public bool MercenaryConfirmed { get; set; }
    public bool InitiatorAcceptedTrade { get; set; }
    public bool ResponderAcceptedTrade { get; set; }
    public ItemRosterElementData[] InitiatorOfferedItems { get; set; } = new ItemRosterElementData[0];
    public ItemRosterElementData[] ResponderOfferedItems { get; set; } = new ItemRosterElementData[0];
    public int InitiatorOfferedGold { get; set; }
    public int ResponderOfferedGold { get; set; }
    public string[] InitiatorOfferedFiefs { get; set; } = new string[0];
    public string[] ResponderOfferedFiefs { get; set; } = new string[0];
    public TroopRosterElementData[] InitiatorOfferedPrisoners { get; set; } = new TroopRosterElementData[0];
    public TroopRosterElementData[] ResponderOfferedPrisoners { get; set; } = new TroopRosterElementData[0];
    public TroopRosterElementData[] InitiatorOfferedTroops { get; set; } = new TroopRosterElementData[0];
    public TroopRosterElementData[] ResponderOfferedTroops { get; set; } = new TroopRosterElementData[0];
    public bool InitiatorOfferedPeace { get; set; }
    public bool ResponderOfferedPeace { get; set; }
    public bool InitiatorOfferedBloodFeudSettlement { get; set; }
    public bool ResponderOfferedBloodFeudSettlement { get; set; }
    public PlayerPartyMarriageOfferData[] InitiatorOfferedMarriages { get; set; } = System.Array.Empty<PlayerPartyMarriageOfferData>();
    public PlayerPartyMarriageOfferData[] ResponderOfferedMarriages { get; set; } = System.Array.Empty<PlayerPartyMarriageOfferData>();
    public string[] InitiatorOfferedShips { get; set; } = System.Array.Empty<string>();
    public string[] ResponderOfferedShips { get; set; } = System.Array.Empty<string>();
    public Kingdom TargetKingdom { get; set; }
    // When either player was last sent a state, the pvpResponseTimerSeconds clock counts from here.
    public DateTime StateChangedUtc { get; set; }
    // Whether pvpBlockLeave took Leave out of the responder's last state.
    public bool IsLeaveHidden { get; set; }

    public HashSet<PlayerPartyInteractionOption> InitiatorOptions { get; } = new HashSet<PlayerPartyInteractionOption>();
    public HashSet<PlayerPartyInteractionOption> InitiatorEnabledOptions { get; } = new HashSet<PlayerPartyInteractionOption>();
    // A record of the responder's last state as built, Leave included, so peace can send it again with Leave back.
    // Not what the responder may pick, because a Leave that pvpBlockLeave hid is still in it.
    public PlayerPartyInteractionPhase LastResponderPhase { get; private set; }
    public PlayerPartyInteractionProposal LastResponderProposal { get; private set; }
    public HashSet<PlayerPartyInteractionOption> LastResponderOptions { get; } = new HashSet<PlayerPartyInteractionOption>();
    public HashSet<PlayerPartyInteractionOption> LastResponderEnabledOptions { get; } = new HashSet<PlayerPartyInteractionOption>();

    public PlayerPartyInteractionSession(
        string sessionId,
        string initiatorPartyId,
        string responderPartyId,
        string initiatorName,
        string responderName,
        NetPeer initiatorPeer,
        bool isHostile = false)
    {
        SessionId = sessionId;
        InitiatorPartyId = initiatorPartyId;
        ResponderPartyId = responderPartyId;
        InitiatorName = initiatorName;
        ResponderName = responderName;
        InitiatorPeer = initiatorPeer;
        IsHostile = isHostile;
    }

    /// <summary>Enables or disables an option the initiator already has. Returns whether that changed it.</summary>
    public bool SetInitiatorOptionEnabled(PlayerPartyInteractionOption option, bool enabled)
        => InitiatorOptions.Contains(option) && (enabled ? InitiatorEnabledOptions.Add(option) : InitiatorEnabledOptions.Remove(option));

    public bool ContainsParty(string partyId)
        => partyId == InitiatorPartyId || partyId == ResponderPartyId;

    public string GetOtherPartyId(string partyId)
        => partyId == InitiatorPartyId ? ResponderPartyId : InitiatorPartyId;

    public string GetOtherName(string partyId)
        => partyId == InitiatorPartyId ? ResponderName : InitiatorName;

    public bool IsInitiator(string partyId)
        => partyId == InitiatorPartyId;

    // The responder has a proposal to answer, so the server takes their answer and the timer waits on them.
    public bool IsResponderTurn()
    {
        switch (Proposal)
        {
            case PlayerPartyInteractionProposal.None:
                return false;
            case PlayerPartyInteractionProposal.HostileDemand:
                return HostileDemandConfirmed;
            case PlayerPartyInteractionProposal.Mercenary:
                return MercenaryConfirmed;
            default:
                return true;
        }
    }

    public void RecordResponderState(
        PlayerPartyInteractionPhase phase,
        PlayerPartyInteractionProposal proposal,
        PlayerPartyInteractionOption[] options,
        PlayerPartyInteractionOption[] enabledOptions)
    {
        LastResponderPhase = phase;
        LastResponderProposal = proposal;
        LastResponderOptions.Clear();
        LastResponderOptions.UnionWith(options);
        LastResponderEnabledOptions.Clear();
        LastResponderEnabledOptions.UnionWith(enabledOptions);
    }

    public void SetTradeOffer(
        string partyId,
        ItemRosterElementData[] offeredItems,
        TroopRosterElementData[] offeredTroops,
        int offeredGold,
        string[] offeredFiefs,
        TroopRosterElementData[] offeredPrisoners,
        bool offeredPeace,
        PlayerPartyMarriageOfferData[] offeredMarriages,
        bool offeredBloodFeudSettlement,
        string[] offeredShips)
    {
        if (partyId == InitiatorPartyId)
        {
            InitiatorOfferedItems = offeredItems ?? new ItemRosterElementData[0];
            InitiatorOfferedTroops = offeredTroops ?? new TroopRosterElementData[0];
            InitiatorOfferedGold = offeredGold;
            InitiatorOfferedFiefs = offeredFiefs ?? new string[0];
            InitiatorOfferedPrisoners = offeredPrisoners ?? new TroopRosterElementData[0];
            InitiatorOfferedPeace = offeredPeace;
            InitiatorOfferedMarriages = offeredMarriages ?? System.Array.Empty<PlayerPartyMarriageOfferData>();
            InitiatorOfferedBloodFeudSettlement = offeredBloodFeudSettlement;
            InitiatorOfferedShips = offeredShips ?? System.Array.Empty<string>();
            return;
        }

        if (partyId == ResponderPartyId)
        {
            ResponderOfferedItems = offeredItems ?? new ItemRosterElementData[0];
            ResponderOfferedTroops = offeredTroops ?? new TroopRosterElementData[0];
            ResponderOfferedGold = offeredGold;
            ResponderOfferedFiefs = offeredFiefs ?? new string[0];
            ResponderOfferedPrisoners = offeredPrisoners ?? new TroopRosterElementData[0];
            ResponderOfferedPeace = offeredPeace;
            ResponderOfferedMarriages = offeredMarriages ?? System.Array.Empty<PlayerPartyMarriageOfferData>();
            ResponderOfferedBloodFeudSettlement = offeredBloodFeudSettlement;
            ResponderOfferedShips = offeredShips ?? System.Array.Empty<string>();
        }
    }
}
