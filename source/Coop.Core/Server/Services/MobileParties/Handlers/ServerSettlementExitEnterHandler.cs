using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Coop.Core.Client.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using Coop.Core.Server.Services.Settlements;
using GameInterface.Services.Ferries.Interfaces;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace Coop.Core.Server.Services.MobileParties.Handlers;

/// <summary>
/// Handles changes to parties for settlement entry and exit.
/// </summary>
public class ServerSettlementExitEnterHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly ISettlementInterface settlementInterface;
    private readonly IKingdomCreationSettlementTracker settlementTracker;
    private readonly ISettlementEncounterDistanceValidator distanceValidator;
    private readonly IPlayerFerryInterface playerFerryInterface;
    private readonly ILogger Logger = LogManager.GetLogger<ServerSettlementExitEnterHandler>();

    // A client whose party is ahead of the server's copy retries its arrival until the copy catches up, so one reason is enough.
    internal static readonly TimeSpan RepeatedRejectionMessageInterval = TimeSpan.FromSeconds(10);
    private readonly Dictionary<(uint PartyId, uint SettlementId, string Reason), long> sentRejectionMessages = new();

    internal Func<long> Timestamp { get; set; } = Stopwatch.GetTimestamp;

    public ServerSettlementExitEnterHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ISettlementInterface settlementInterface,
        IKingdomCreationSettlementTracker settlementTracker,
        ISettlementEncounterDistanceValidator distanceValidator,
        IPlayerFerryInterface playerFerryInterface = null)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.settlementInterface = settlementInterface;
        this.settlementTracker = settlementTracker;
        this.distanceValidator = distanceValidator;
        // Only registered while War Sails is on, which is the only time a client asks for a ferry
        this.playerFerryInterface = playerFerryInterface;
        messageBroker.Subscribe<NetworkRequestStartSettlementEncounter>(Handle);
        messageBroker.Subscribe<NetworkRequestEndSettlementEncounter>(Handle);

        messageBroker.Subscribe<PartyEnterSettlementAttempted>(Handle);
        messageBroker.Subscribe<PartyLeaveSettlementAttempted>(Handle);
        messageBroker.Subscribe<MobilePartyDestroyed>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestStartSettlementEncounter>(Handle);
        messageBroker.Unsubscribe<NetworkRequestEndSettlementEncounter>(Handle);

        messageBroker.Unsubscribe<PartyEnterSettlementAttempted>(Handle);
        messageBroker.Unsubscribe<PartyLeaveSettlementAttempted>(Handle);
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle);
    }

    // A re-registered party gets its retired handle back, so it must not inherit the old party's quiet period.
    private void Handle(MessagePayload<MobilePartyDestroyed> payload)
    {
        if (!objectManager.TryGetHandle(payload.What.MobileParty, out var handle)) return;

        RemoveRejectionMessages(key => key.PartyId == handle);
    }

    private void Handle(MessagePayload<NetworkRequestStartSettlementEncounter> obj)
    {
        var payload = obj.What;
        var peer = (NetPeer)obj.Who;

        GameThread.RunSafe(() =>
        {
#if DEBUG
            Logger.Debug("SettlementEncounterRecovery phase=receive partyHandle={PartyHandle} settlementHandle={SettlementHandle}",
                payload.PartyId, payload.SettlementId);
#endif
            if (!DoesPeerControlParty(peer, payload.PartyId))
            {
                RejectSettlementEncounter(peer, payload, "your party is not controlled by you");
                return;
            }

            if (!objectManager.TryGetObjectWithLogging(payload.PartyId, out MobileParty mobileParty))
            {
                RejectSettlementEncounter(peer, payload, "your party is no longer available");
                return;
            }
            if (!objectManager.TryGetObjectWithLogging(payload.SettlementId, out Settlement settlement))
            {
                RejectSettlementEncounter(peer, payload, "the settlement is no longer available");
                return;
            }

            if (mobileParty.Party?.MapEventSide != null)
            {
                Logger.Warning(
                    "Rejecting settlement entry for party {PartyId} because it is already in a map event",
                    payload.PartyId);
                RejectSettlementEncounter(peer, payload, "your party is already in a map event");
                return;
            }

            if (mobileParty.CurrentSettlement != null)
            {
                if (mobileParty.CurrentSettlement == settlement)
                {
#if DEBUG
                    Logger.Debug("SettlementEncounterRecovery phase=approve branch=already-inside partyHandle={PartyHandle} settlementHandle={SettlementHandle}",
                        payload.PartyId, payload.SettlementId);
#endif
                    network.Send(peer, new NetworkStartSettlementEncounter(payload));
                }
                else
                {
                    Logger.Warning(
                        "Rejecting settlement entry for party {PartyId} because it is already in settlement {SettlementId}",
                        payload.PartyId,
                        objectManager.TryGetId(mobileParty.CurrentSettlement, out var currentSettlementId)
                            ? currentSettlementId
                            : mobileParty.CurrentSettlement.StringId);
                    RejectSettlementEncounter(
                        peer,
                        payload,
                        "your party is already inside another settlement");
                }
                return;
            }
                        
            if (!distanceValidator.TryValidate(mobileParty, settlement, out var rejectionReason))
            {
                Logger.Warning(
                    "Rejecting settlement entry for party {PartyId} at {SettlementId}: {Reason}",
                    payload.PartyId,
                    payload.SettlementId,
                    rejectionReason);
                settlementInterface.CorrectPartyPosition(mobileParty);
                RejectSettlementEncounter(peer, payload, rejectionReason);
                return;
            }

#if DEBUG
            Logger.Debug("SettlementEncounterRecovery phase=approve branch=validated-entry partyHandle={PartyHandle} settlementHandle={SettlementHandle}",
                payload.PartyId, payload.SettlementId);
#endif
            // Vanilla starts under-siege and under-raid encounters outside the settlement.
            bool startsOutside = settlement.IsUnderSiege || (settlement.IsVillage && settlement.IsUnderRaid);
            if (!startsOutside)
            {
                network.SendAllBut(peer, new NetworkPartyEnterSettlement(
                    payload.SettlementId,
                    payload.PartyId));

                settlementInterface.PartyEnterSettlement(mobileParty, settlement);
            }

            // The approval opens the client's town menu, whose Set sail option reads the fleet the entry anchored, so it goes last
            network.Send(peer, new NetworkStartSettlementEncounter(payload));
        }, context: nameof(NetworkRequestStartSettlementEncounter));
    }

    private void RejectSettlementEncounter(
        NetPeer peer,
        NetworkRequestStartSettlementEncounter payload,
        string reason)
    {
#if DEBUG
        Logger.Debug("SettlementEncounterRecovery phase=reject partyHandle={PartyHandle} settlementHandle={SettlementHandle} reason={Reason}",
            payload.PartyId, payload.SettlementId, reason);
#endif
        network.Send(peer, new NetworkSettlementEncounterRejected(payload));

        long now = Timestamp();
        RemoveRejectionMessages(key => HasElapsed(sentRejectionMessages[key], now, RepeatedRejectionMessageInterval));

        var messageKey = (payload.PartyId, payload.SettlementId, reason);
        if (sentRejectionMessages.ContainsKey(messageKey))
            return;

        sentRejectionMessages[messageKey] = now;
        network.Send(
            peer,
            new SendInformationMessage($"Unable to enter the settlement: {reason}."));
    }

    private void RemoveRejectionMessages(Func<(uint PartyId, uint SettlementId, string Reason), bool> match)
    {
        foreach (var key in sentRejectionMessages.Keys.Where(match).ToList())
            sentRejectionMessages.Remove(key);
    }

    // Compared in stopwatch ticks, because TimeSpan.FromSeconds rounds to milliseconds on .NET Framework.
    private static bool HasElapsed(long from, long to, TimeSpan span) =>
        to - from >= (long)(span.TotalSeconds * Stopwatch.Frequency);

    private void Handle(MessagePayload<NetworkRequestEndSettlementEncounter> obj)
    {
        var payload = obj.What;
        var peer = (NetPeer)obj.Who;

        GameThread.RunSafe(() =>
        {
            if (!DoesPeerControlParty(peer, payload.PartyId))
            {
                RejectSettlementEncounterLeave(
                    peer,
                    payload.PartyId,
                    "your party is not controlled by you");
                return;
            }

            bool partyAvailable = objectManager.TryGetObjectWithLogging(
                payload.PartyId,
                out MobileParty mobileParty);

            if (partyAvailable &&
                objectManager.TryGetId(mobileParty, out var mobilePartyId) &&
                settlementTracker.TryConsumeLeave(mobileParty, mobilePartyId))
            {
                network.Send(
                    peer,
                    new NetworkSettlementEncounterLeaveResult(
                        payload.PartyId,
                        SettlementEncounterLeaveOutcome.Suppressed));
                return;
            }

            if (!partyAvailable)
            {
                RejectSettlementEncounterLeave(
                    peer,
                    payload.PartyId,
                    "your party is no longer available");
                return;
            }

            var leftSettlement = mobileParty.CurrentSettlement;

            // A ferry the party can't take keeps it in the village menu, like vanilla's disabled option
            bool takesFerry = payload.LeaveType == SettlementLeaveType.Ferry;
            if (takesFerry && (playerFerryInterface == null || !playerFerryInterface.CanTakeFerry(mobileParty, leftSettlement)))
            {
                RejectSettlementEncounterLeave(peer, payload.PartyId, "the ferry can't take your party");
                return;
            }

            LeaveRaidDefenderMapEvent(mobileParty);
            LeaveHideoutMapEvent(mobileParty);

            // Vanilla disembarks before leaving, otherwise leaving at sea resets the anchor
            if (payload.LeaveType == SettlementLeaveType.Disembark && leftSettlement != null)
            {
                settlementInterface.PartyDisembark(mobileParty, leftSettlement);
            }

            if (payload.LeaveType == SettlementLeaveType.SetSail)
            {
                settlementInterface.PartyLeaveAndSetSail(mobileParty);
            }
            else
            {
                settlementInterface.PartyLeaveSettlement(mobileParty);
            }

            if (takesFerry)
            {
                playerFerryInterface.StartFerry(mobileParty, leftSettlement);
            }

            network.Send(
                peer,
                new NetworkSettlementEncounterLeaveResult(
                    payload.PartyId,
                    SettlementEncounterLeaveOutcome.Applied));

            network.SendAllBut(
                peer,
                new NetworkPartyLeaveSettlement(payload.PartyId));

            messageBroker.Publish(this, new SettlementEncounterLeaveApplied(mobileParty, leftSettlement));
        }, context: nameof(NetworkRequestEndSettlementEncounter));
    }

    private void LeaveRaidDefenderMapEvent(MobileParty mobileParty)
    {
        var party = mobileParty.Party;
        var mapEvent = party.MapEvent;
        // Detach a leaving village defender before the settlement reply closes its menus.
        if (mapEvent.IsLiveRaid() && party.MapEventSide == mapEvent.DefenderSide)
            messageBroker.Publish(this, new PlayerLeaveBattleAttempted(party, finishLocalMenus: false));
    }

    private void LeaveHideoutMapEvent(MobileParty mobileParty)
    {
        var party = mobileParty.Party;
        var mapEvent = party.MapEvent;
        if (mapEvent?.EventType != MapEvent.BattleTypes.Hideout) return;

        foreach (var player in playerManager.Players)
        {
            if (playerManager.IsConnected(player) &&
                objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var participant) &&
                participant != mobileParty && participant.Party.MapEventSide == party.MapEventSide)
            {
                messageBroker.Publish(this, new PlayerLeaveBattleAttempted(party));
                return;
            }
        }

        messageBroker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
    }

    private bool DoesPeerControlParty(NetPeer peer, uint partyId)
    {
        if (playerManager.TryGetPlayer(peer, out var player) &&
            objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty) &&
            objectManager.TryGetHandle(playerParty, out var playerPartyHandle) &&
            playerPartyHandle == partyId)
            return true;

        Logger.Warning(
            "Rejecting settlement encounter request from a peer that does not control party {PartyId}",
            partyId);
        return false;
    }

    private void RejectSettlementEncounterLeave(
        NetPeer peer,
        uint partyId,
        string reason)
    {
        network.Send(
            peer,
            new NetworkSettlementEncounterLeaveResult(
                partyId,
                SettlementEncounterLeaveOutcome.Suppressed));
        network.Send(
            peer,
            new SendInformationMessage(
                $"Unable to leave the settlement: {reason}."));
    }

    private void Handle(MessagePayload<PartyEnterSettlementAttempted> obj)
    {
        var payload = obj.What;

        if (!objectManager.TryGetHandleWithLogging(payload.Settlement, out var settlementId)) return;
        if (!objectManager.TryGetHandleWithLogging(payload.MobileParty, out var mobilePartyId)) return;

        network.SendAll(new NetworkPartyEnterSettlement(settlementId, mobilePartyId));

        settlementInterface.OnPartyEnteredSettlement(payload.Settlement, payload.MobileParty);
    }

    private void Handle(MessagePayload<PartyLeaveSettlementAttempted> obj)
    {
        var payload = obj.What;

        if (!objectManager.TryGetIdWithLogging(payload.MobileParty, out var mobilePartyId)) return;

        if (settlementTracker.TryConsumeLeave(payload.MobileParty, mobilePartyId))
        {
            return;
        }
        if (!objectManager.TryGetHandleWithLogging(payload.MobileParty, out var mobilePartyHandle)) return;
        network.SendAll(new NetworkPartyLeaveSettlement(mobilePartyHandle));

        settlementInterface.OnPartyLeftSettlement(payload.MobileParty);
    }
}
