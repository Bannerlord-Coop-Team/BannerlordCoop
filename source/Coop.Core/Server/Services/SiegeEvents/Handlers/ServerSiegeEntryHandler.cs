using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Client.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Messages;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.Settlements;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using GameInterface.Services.BesiegerCamps.Extensions;
using GameInterface.Services.BesiegerCamps.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Interfaces;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Services.SiegeEvents.Messages;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;

namespace Coop.Core.Server.Services.SiegeEvents.Handlers;

/// <summary>
/// Runs client siege entry and exit requests authoritatively. The approval is sent from inside the
/// game-thread closure after the world change, so the reliable-ordered channel delivers the siege
/// object creates and camp writes to the requester before its local menu continuation runs.
/// </summary>
internal class ServerSiegeEntryHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerSiegeEntryHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly ISettlementEncounterDistanceValidator distanceValidator;
    private readonly ISiegeEventInterface siegeEventInterface;
    private readonly ISettlementInterface settlementInterface;
    private readonly ISiegeBreakOut breakOut;
    private readonly IBreakInReceipts breakInReceipts;

    public ServerSiegeEntryHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ISettlementEncounterDistanceValidator distanceValidator,
        ISiegeEventInterface siegeEventInterface,
        ISettlementInterface settlementInterface,
        ISiegeBreakOut breakOut,
        IBreakInReceipts breakInReceipts)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.distanceValidator = distanceValidator;
        this.siegeEventInterface = siegeEventInterface;
        this.settlementInterface = settlementInterface;
        this.breakOut = breakOut;
        this.breakInReceipts = breakInReceipts;
        messageBroker.Subscribe<NetworkRequestBesiegeSettlement>(HandleBesiege);
        messageBroker.Subscribe<NetworkRequestJoinSiegeCamp>(HandleJoin);
        messageBroker.Subscribe<NetworkRequestBreakSiege>(HandleBreak);
        messageBroker.Subscribe<NetworkRequestSiegeAssault>(HandleAssault);
        messageBroker.Subscribe<NetworkRequestCampAssault>(HandleCampAssault);
        messageBroker.Subscribe<SiegeAssaultStarted>(HandleAssaultStarted);
        messageBroker.Subscribe<SiegePreparationStarted>(HandlePreparationStarted);
        messageBroker.Subscribe<SiegeEndedWithoutBattle>(HandleSiegeEnded);
        messageBroker.Subscribe<PartyLeftSiegeByDiplomacy>(HandleLeftByDiplomacy);
        messageBroker.Subscribe<SiegeCampPositionRolled>(HandleCampPosition);
        messageBroker.Subscribe<NetworkRequestBreakInContinuation>(HandleBreakInContinuation);
    }

    private void HandleBreakInContinuation(MessagePayload<NetworkRequestBreakInContinuation> payload)
    {
        var obj = payload.What;
        if (!(payload.Who is NetPeer peer))
        {
            Logger.Error("Received {Message} with no originating peer", nameof(NetworkRequestBreakInContinuation));
            return;
        }

        GameThread.RunSafe(() =>
        {
            bool approved;
            try
            {
                approved = TryApplyBreakInContinuation(peer, obj);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply break-in continuation request {RequestId}", obj.RequestId);
                approved = false;
            }

            SendBreakInContinuationResult(peer, obj, approved);
        }, context: nameof(HandleBreakInContinuation));
    }

    private bool TryApplyBreakInContinuation(
        NetPeer peer,
        NetworkRequestBreakInContinuation request)
    {
        if (!DoesPeerControlParty(peer, request)) return false;

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(request.PartyId, out var party) ||
            !objectManager.TryGetObjectWithLogging<Settlement>(request.SettlementId, out var settlement))
            return false;

        var alreadyEntered = ReferenceEquals(party.CurrentSettlement, settlement);
        // Getting in needs the break in troops paid first, unless breaking in costs nothing (vanilla then goes straight in).
        // A party already inside only gets the entry resent.
        if (!breakOut.CanJoinDefenders(party, settlement, alreadyEntered) ||
            (!alreadyEntered && !breakInReceipts.IsPaid(party, settlement.SiegeEvent) &&
            breakOut.GetBreakInCasualties(party, settlement.SiegeEvent) > 0))
        {
            Logger.Warning("Rejecting break-in request {RequestId} for party {PartyId} and settlement {SettlementId}",
                request.RequestId, request.PartyId, request.SettlementId);
            return false;
        }

        if (alreadyEntered)
        {
            if (!objectManager.TryGetHandleWithLogging(settlement, out var settlementHandle) ||
                !objectManager.TryGetHandleWithLogging(party, out var partyHandle))
                return false;
            network.Send(peer, new NetworkPartyEnterSettlement(settlementHandle, partyHandle));
        }
        else
        {
            settlementInterface.PartyEnterSettlement(party, settlement);
        }

        if (!ReferenceEquals(party.CurrentSettlement, settlement)) return false;
        breakInReceipts.Remove(party);
        return true;
    }

    private bool DoesPeerControlParty(
        NetPeer peer,
        NetworkRequestBreakInContinuation request)
    {
        if (playerManager.TryGetPlayer(peer, out var player) &&
            player.MobilePartyId == request.PartyId)
            return true;

        Logger.Warning("Rejecting break-in request {RequestId} from a peer that does not control party {PartyId}",
            request.RequestId, request.PartyId);
        return false;
    }

    private void SendBreakInContinuationResult(
        NetPeer peer,
        NetworkRequestBreakInContinuation request,
        bool approved)
    {
        network.Send(peer, new NetworkBreakInContinuationApproved(
            request.RequestId,
            request.SettlementId,
            approved));
    }

    // Runs on the game thread already; joins defenders with patches live before broadcasting the prompts.
    private void HandleAssaultStarted(MessagePayload<SiegeAssaultStarted> payload)
    {
        var obj = payload.What;

        JoinConnectedSettlementDefenders(obj.AttackerParty, obj.Settlement);

        if (!objectManager.TryGetIdWithLogging(obj.AttackerParty, out var attackerPartyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.Settlement, out var settlementId)) return;

        // Broadcast; each client checks locally whether its party is inside the settlement.
        network.SendAll(new NetworkPromptSiegeDefense(attackerPartyId, settlementId));
        // Also prompt the besieging players to adopt the replicated assault as their encounter so they can enter it.
        network.SendAll(new NetworkPromptSiegeAssault(attackerPartyId, settlementId));
    }

    private void JoinConnectedSettlementDefenders(MobileParty attackerParty, Settlement settlement)
    {
        var mapEvent = attackerParty?.MapEvent;
        var defenderSide = mapEvent?.DefenderSide;
        if (defenderSide == null) return;

        foreach (var player in playerManager.Players)
        {
            if (!playerManager.IsConnected(player)) continue;
            if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) continue;
            if (party.CurrentSettlement != settlement || party.Party.MapEventSide != null) continue;
            if (!mapEvent.CanPartyJoinBattle(party.Party, BattleSideEnum.Defender)) continue;

            party.Party.MapEventSide = defenderSide;
        }
    }

    // Runs on the game thread already — published from the StartSiegeEvent postfix, after the whole siege
    // graph was broadcast, so the prompt arrives behind it on the reliable-ordered channel.
    private void HandlePreparationStarted(MessagePayload<SiegePreparationStarted> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.BesiegerParty, out var attackerPartyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.Settlement, out var settlementId)) return;

        // Broadcast; each client checks locally whether its party is inside the settlement.
        network.SendAll(new NetworkPromptSiegePreparation(attackerPartyId, settlementId));
    }

    // Runs on the game thread already — published from the FinalizeSiegeEvent finalizer, behind the
    // replicated siege teardown.
    private void HandleSiegeEnded(MessagePayload<SiegeEndedWithoutBattle> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.Settlement, out var settlementId)) return;

        string leaderPartyId = null;
        if (obj.LeaderParty != null && playerManager.Contains(obj.LeaderParty))
            objectManager.TryGetIdWithLogging(obj.LeaderParty, out leaderPartyId);

        network.SendAll(new NetworkPromptSiegeEnded(
            settlementId,
            obj.BesiegerDefeated,
            leaderPartyId,
            GetPlayerPartyIds(obj.AttackerParties),
            GetPlayerPartyIds(obj.DefenderParties),
            obj.InterruptedActiveAssault));
    }

    // Runs on the game thread already, published from the server's siege continuity check after the party's
    // camp or settlement leave was sent.
    private void HandleLeftByDiplomacy(MessagePayload<PartyLeftSiegeByDiplomacy> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.Party, out var partyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.Faction, out var factionId)) return;

        // Broadcast; each client checks locally whether its own party left.
        network.SendAll(new NetworkPromptSiegeLeftByDiplomacy(partyId, factionId));
    }

    private string[] GetPlayerPartyIds(IEnumerable<MobileParty> parties)
    {
        var ids = new List<string>();
        foreach (var party in parties)
        {
            if (party == null || !playerManager.Contains(party)) continue;
            if (objectManager.TryGetIdWithLogging(party, out var partyId))
                ids.Add(partyId);
        }

        return ids.ToArray();
    }

    private static bool IsCampOpenToAttack(Settlement settlement, SiegeEvent siege)
    {
        if (siege == null || settlement.SiegeEvent != siege) return false;
        var camp = siege.BesiegerCamp;
        var leader = camp?.LeaderParty;
        return leader != null && leader.BesiegerCamp == camp && camp.HasPlayer() &&
            leader.MapEvent == null && settlement.Party?.MapEvent == null;
    }

    private void HandleCampAssault(MessagePayload<NetworkRequestCampAssault> payload)
    {
        GameThread.RunSafe(() => AttackCamp((NetPeer)payload.Who, payload.What), context: nameof(AttackCamp));
    }

    private void AttackCamp(NetPeer peer, NetworkRequestCampAssault request)
    {
        if (!playerManager.IsSenderControllingParty(peer, request.PartyId) ||
            !objectManager.TryGetObjectWithLogging<MobileParty>(request.PartyId, out var party) ||
            !objectManager.TryGetObjectWithLogging<Settlement>(request.SettlementId, out var settlement))
        {
            Logger.Warning("Rejecting camp attack at {SettlementId}: the requester no longer controls {PartyId} or the party or settlement is gone",
                request.SettlementId, request.PartyId);
            network.Send(peer, new NetworkCampAssaultDenied(CampAssaultDeniedReason.SiegeChanged));
            return;
        }

        var campOpen = objectManager.TryGetObjectWithLogging<SiegeEvent>(request.SiegeId, out var siege) &&
            IsCampOpenToAttack(settlement, siege);
        var canJoinDefenders = breakOut.CanJoinDefenders(party, settlement, alreadyEntered: false);
        if (!campOpen || !canJoinDefenders)
        {
            Logger.Warning("Rejecting camp attack by {PartyId} at {SettlementId}. Camp open={CampOpen}, " +
                "can join defenders={CanJoinDefenders}, leader in battle={LeaderBusy}, settlement in battle={SettlementBusy}",
                request.PartyId, request.SettlementId, campOpen, canJoinDefenders,
                settlement.SiegeEvent?.BesiegerCamp?.LeaderParty?.MapEvent != null, settlement.Party?.MapEvent != null);
            network.Send(peer, new NetworkCampAssaultDenied(CampAssaultDeniedReason.SiegeChanged));
            return;
        }

        if (!distanceValidator.TryValidate(party, settlement, out var reason))
        {
            Logger.Warning("Rejecting camp attack by {PartyId} at {SettlementId}: {Reason}", request.PartyId, request.SettlementId, reason);
            settlementInterface.CorrectPartyPosition(party);
            network.Send(peer, new NetworkCampAssaultDenied(CampAssaultDeniedReason.OutOfRange));
            return;
        }

        // All participants adopt the event from the replicated party adds, including the requester.
        StartBattleAction.Apply(party.Party, siege.BesiegerCamp.LeaderParty.Party);
    }

    private void HandleAssault(MessagePayload<NetworkRequestSiegeAssault> payload)
    {
        var obj = payload.What;
        var peer = payload.Who as NetPeer;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingParty(peer, obj.PartyId)) return;
            if (!objectManager.TryGetObjectWithLogging<MobileParty>(obj.PartyId, out var party)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.SettlementId, out var settlement)) return;

            var camp = settlement.SiegeEvent?.BesiegerCamp;
            if (camp == null || !ReferenceEquals(party.BesiegerCamp, camp))
            {
                Logger.Warning("Party {PartyId} tried to assault {SettlementId} while not in its besieger camp", obj.PartyId, obj.SettlementId);
                network.Send(peer, new NetworkSiegeAssaultDenied(SiegeAssaultDeniedReason.NotInCamp));
                return;
            }

            if (settlement.Party.MapEvent != null)
            {
                // A repeat click can catch a besieger up to an assault that's already running.
                if (settlement.Party.MapEvent.IsSiegeAssault && objectManager.TryGetId(camp.LeaderParty, out var leaderId))
                    network.SendAll(new NetworkPromptSiegeAssault(leaderId, obj.SettlementId));
                return;
            }

            if (!ReferenceEquals(camp.LeaderParty, party))
            {
                Logger.Warning("Party {PartyId} tried to assault {SettlementId} while not leading its besieger camp", obj.PartyId, obj.SettlementId);
                network.Send(peer, new NetworkSiegeAssaultDenied(SiegeAssaultDeniedReason.NotCampLeader));
                return;
            }

            // A relief battle occupies the camp leader but leaves the settlement party free.
            if (party.MapEvent != null)
            {
                Logger.Warning("Rejecting assault by {PartyId} at {SettlementId} because the camp leader is in battle", obj.PartyId, obj.SettlementId);
                return;
            }

            // The client reroutes the menu consequence, so check preparations on the server too.
            if (!camp.IsPreparationComplete)
            {
                Logger.Warning("Party {PartyId} tried to assault {SettlementId} before siege preparations completed", obj.PartyId, obj.SettlementId);
                return;
            }

            // Keep patches live so the map event registers, replicates and prompts both sides.
            StartBattleAction.ApplyStartAssaultAgainstWalls(party, settlement);
        });
    }

    // Runs on the game thread already — published from the party-joined-siege patch; only resolves an id and broadcasts, so no GameThread.RunSafe.
    private void HandleCampPosition(MessagePayload<SiegeCampPositionRolled> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.Party, out var partyId)) return;

        network.SendAll(new NetworkSnapSiegeCampPartyPosition(partyId, obj.Position));
    }

    private void HandleBesiege(MessagePayload<NetworkRequestBesiegeSettlement> payload)
    {
        var obj = payload.What;
        var peer = (NetPeer)payload.Who;

        GameThread.RunSafe(
            () => HandleEntry(
                peer,
                obj.PartyId,
                obj.SettlementId,
                SiegeEntryAction.Besiege),
            context: nameof(NetworkRequestBesiegeSettlement));
    }

    private void HandleJoin(MessagePayload<NetworkRequestJoinSiegeCamp> payload)
    {
        var obj = payload.What;
        var peer = (NetPeer)payload.Who;

        GameThread.RunSafe(
            () => HandleEntry(
                peer,
                obj.PartyId,
                obj.SettlementId,
                SiegeEntryAction.Join),
            context: nameof(NetworkRequestJoinSiegeCamp));
    }

    private void HandleEntry(
        NetPeer peer,
        string partyId,
        string settlementId,
        SiegeEntryAction action)
    {
        if (!playerManager.TryGetPlayer(peer, out var player) ||
            player.MobilePartyId != partyId)
        {
            RejectEntry(peer, partyId, settlementId, action, "your party is not controlled by you");
            return;
        }

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(partyId, out var party) ||
            !objectManager.TryGetObjectWithLogging<Settlement>(settlementId, out var settlement))
        {
            SendEntryRejection(
                peer,
                settlementId,
                action,
                "your party or the settlement is no longer available");
            return;
        }

        try
        {
            var targetCamp = settlement.SiegeEvent?.BesiegerCamp;
            if (targetCamp != null &&
                ReferenceEquals(party.BesiegerCamp, targetCamp))
            {
                SendEntryResult(peer, settlementId, action, approved: true);
                return;
            }

            if (!TryValidateEntry(party, settlement, action, out var rejectionReason))
            {
                RejectEntry(peer, partyId, settlementId, action, rejectionReason);
                return;
            }

            if (action == SiegeEntryAction.Besiege)
                siegeEventInterface.StartSiegeEvent(party, settlement);
            else
                siegeEventInterface.JoinSiegeCamp(party, settlement);
        }
        catch (Exception exception)
        {
            Logger.Error(
                exception,
                "Failed to apply {Action} entry for party {PartyId} at {SettlementId}",
                action,
                partyId,
                settlementId);
            SendEntryRejection(
                peer,
                settlementId,
                action,
                "the server could not apply the request");
            return;
        }

        SendEntryResult(peer, settlementId, action, approved: true);
    }

    private bool TryValidateEntry(
        MobileParty party,
        Settlement settlement,
        SiegeEntryAction action,
        out string rejectionReason)
    {
        rejectionReason = null;

        if (!party.IsActive || party.Party == null)
            rejectionReason = "your party is inactive";
        else if (settlement.Party == null || !settlement.IsFortification)
            rejectionReason = "the target is not a fortification";
        else if (party.MapEvent != null)
            rejectionReason = "your party is already in a map event";
        else if (party.CurrentSettlement != null && party.CurrentSettlement != settlement)
            rejectionReason = "your party is inside another settlement";
        else if (party.BesiegerCamp != null)
            rejectionReason = "your party is already in another siege camp";
        else if (!distanceValidator.TryValidate(party, settlement, out var distanceRejectionReason))
        {
            rejectionReason = distanceRejectionReason;
            settlementInterface.CorrectPartyPosition(party);
        }
        else if ((party.ActualClan != null && party.ActualClan == settlement.OwnerClan) ||
            (party.MapFaction != null && party.MapFaction == settlement.MapFaction))
            rejectionReason = "your party belongs to the defending faction";
        else if (party.MapFaction == null ||
            settlement.MapFaction == null ||
            !FactionManager.IsAtWarAgainstFaction(party.MapFaction, settlement.MapFaction))
            rejectionReason = "your party is not at war with the settlement";
        else if (action == SiegeEntryAction.Besiege &&
            (settlement.SiegeEvent != null || party.Party.NumberOfHealthyMembers <= 0))
            rejectionReason = "your party cannot begin this siege";
        else if (action == SiegeEntryAction.Join &&
            (settlement.SiegeEvent == null ||
            !settlement.SiegeEvent.CanPartyJoinSide(party.Party, BattleSideEnum.Attacker)))
            rejectionReason = "your party cannot join the attacking side";

        return rejectionReason == null;
    }

    private void RejectEntry(
        NetPeer peer,
        string partyId,
        string settlementId,
        SiegeEntryAction action,
        string reason)
    {
        Logger.Warning(
            "Rejected {Action} entry for party {PartyId} at {SettlementId}: {Reason}",
            action,
            partyId,
            settlementId,
            reason);
        SendEntryRejection(peer, settlementId, action, reason);
    }

    private void SendEntryRejection(
        NetPeer peer,
        string settlementId,
        SiegeEntryAction action,
        string reason)
    {
        SendEntryResult(peer, settlementId, action, approved: false);

        var actionText = action == SiegeEntryAction.Besiege
            ? "begin the siege"
            : "join the siege";
        network.Send(
            peer,
            new SendInformationMessage($"Unable to {actionText}: {reason}."));
    }

    private void SendEntryResult(
        NetPeer peer,
        string settlementId,
        SiegeEntryAction action,
        bool approved)
    {
        if (action == SiegeEntryAction.Besiege)
        {
            network.Send(peer, new NetworkBesiegeSettlementApproved(approved));
            return;
        }

        network.Send(peer, new NetworkJoinSiegeCampApproved(settlementId, approved));
    }

    private enum SiegeEntryAction
    {
        Besiege,
        Join,
    }

    private void HandleBreak(MessagePayload<NetworkRequestBreakSiege> payload)
    {
        var obj = payload.What;
        var peer = (NetPeer)payload.Who;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MobileParty>(obj.PartyId, out var party)) return;

            if (party.Party.LeavesSiegeWithBattle(breakSiege: true))
            {
                messageBroker.Publish(
                    party,
                    new PlayerLeaveBattleAttempted(party.Party, obj.FinishLocalMenus, breakSiege: true));
                network.Send(peer, new NetworkBreakSiegeApproved(
                    SiegeBreakOutcome.Applied,
                    obj.FinishLocalMenus,
                    battleLeaveApplied: true));
                return;
            }

            if (party.BesiegerCamp == null)
            {
                Logger.Information("Party {PartyId} already left its siege camp", obj.PartyId);
                network.Send(peer, new NetworkBreakSiegeApproved(
                    SiegeBreakOutcome.AlreadyLeft,
                    obj.FinishLocalMenus));
                return;
            }

            siegeEventInterface.BreakSiege(party);

            network.Send(peer, new NetworkBreakSiegeApproved(
                SiegeBreakOutcome.Applied,
                obj.FinishLocalMenus));
        });
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestBesiegeSettlement>(HandleBesiege);
        messageBroker.Unsubscribe<NetworkRequestJoinSiegeCamp>(HandleJoin);
        messageBroker.Unsubscribe<NetworkRequestBreakSiege>(HandleBreak);
        messageBroker.Unsubscribe<NetworkRequestSiegeAssault>(HandleAssault);
        messageBroker.Unsubscribe<NetworkRequestCampAssault>(HandleCampAssault);
        messageBroker.Unsubscribe<SiegeAssaultStarted>(HandleAssaultStarted);
        messageBroker.Unsubscribe<SiegePreparationStarted>(HandlePreparationStarted);
        messageBroker.Unsubscribe<SiegeEndedWithoutBattle>(HandleSiegeEnded);
        messageBroker.Unsubscribe<PartyLeftSiegeByDiplomacy>(HandleLeftByDiplomacy);
        messageBroker.Unsubscribe<SiegeCampPositionRolled>(HandleCampPosition);
        messageBroker.Unsubscribe<NetworkRequestBreakInContinuation>(HandleBreakInContinuation);
    }
}
