using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using Coop.Core.Client.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using GameInterface.Services.Ferries.Interfaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Settlements.Interfaces;
using System;
using System.Diagnostics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace Coop.Core.Client.Services.MobileParties.Handlers;

/// <summary>
/// Handles changes to parties for settlement entry and exit on the client side.
/// </summary>
public class ClientSettlementExitEnterHandler : IHandler
{
#if DEBUG
    private readonly Serilog.ILogger Logger = global::Common.Logging.LogManager.GetLogger<ClientSettlementExitEnterHandler>();
#endif
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly ISettlementInterface settlementInterface;
    private readonly IHideoutEncounterHold hideoutEncounterHold;
    private readonly IPlayerFerryInterface playerFerryInterface;
    // Local attempts and all response transitions run on the game thread.
    private PendingStart pendingStart;
    private uint pendingLeavePartyId;
    private SettlementLeaveType pendingLeaveType;
    private (MobileParty Party, Settlement Settlement, MapEvent Battle) lastAutomaticRecovery;
    private (uint PartyId, uint SettlementId, long RejectedAt) lastRejectedStart;

    // The server's copy of a moving party can trail the client's, so the map tick would retry a rejected arrival every round trip.
    internal static readonly TimeSpan RejectedEntryRetryDelay = TimeSpan.FromSeconds(1);

    internal Func<long> Timestamp { get; set; } = Stopwatch.GetTimestamp;

    public ClientSettlementExitEnterHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        ISettlementInterface settlementInterface,
        IHideoutEncounterHold hideoutEncounterHold,
        IPlayerFerryInterface playerFerryInterface = null)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.settlementInterface = settlementInterface;
        this.hideoutEncounterHold = hideoutEncounterHold;
        // Only registered while War Sails is on, which is the only time a ferry leave comes back
        this.playerFerryInterface = playerFerryInterface;
        messageBroker.Subscribe<StartSettlementEncounterAttempted>(Handle);
        messageBroker.Subscribe<EndSettlementEncounterAttempted>(Handle);
        messageBroker.Subscribe<NetworkSettlementEncounterLeaveResult>(Handle);
        messageBroker.Subscribe<NetworkStartSettlementEncounter>(Handle);
        messageBroker.Subscribe<NetworkSettlementEncounterRejected>(Handle);

        messageBroker.Subscribe<NetworkPartyEnterSettlement>(Handle);
        messageBroker.Subscribe<NetworkPartyLeaveSettlement>(Handle);
        messageBroker.Subscribe<NetworkPartyLeftBattle>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<StartSettlementEncounterAttempted>(Handle);
        messageBroker.Unsubscribe<EndSettlementEncounterAttempted>(Handle);
        messageBroker.Unsubscribe<NetworkSettlementEncounterLeaveResult>(Handle);
        messageBroker.Unsubscribe<NetworkStartSettlementEncounter>(Handle);
        messageBroker.Unsubscribe<NetworkSettlementEncounterRejected>(Handle);

        messageBroker.Unsubscribe<NetworkPartyEnterSettlement>(Handle);
        messageBroker.Unsubscribe<NetworkPartyLeaveSettlement>(Handle);
        messageBroker.Unsubscribe<NetworkPartyLeftBattle>(Handle);
    }

    private void Handle(MessagePayload<StartSettlementEncounterAttempted> obj)
    {
        var payload = obj.What;

        if (!objectManager.TryGetHandleWithLogging(payload.Party, out var partyId)) return;
        if (!objectManager.TryGetHandleWithLogging(payload.Settlement, out var settlementId)) return;

        if (pendingStart != null)
            return;

        // Automatic recovery has its own repeat guard below, so it never waits on a rejected arrival.
        bool waitingAfterRejection = lastRejectedStart.PartyId == partyId &&
            lastRejectedStart.SettlementId == settlementId &&
            !HasElapsed(lastRejectedStart.RejectedAt, Timestamp(), RejectedEntryRetryDelay);
        if (!payload.IsAutomaticRecovery && waitingAfterRejection)
            return;

        if (payload.IsAutomaticRecovery)
        {
            var recovery = (payload.Party, payload.Settlement, payload.Settlement.Party.MapEvent);
            // A rejected automatic request must not repeat on every map tick.
            if (lastAutomaticRecovery == recovery)
                return;
            lastAutomaticRecovery = recovery;
        }

        var request = new NetworkRequestStartSettlementEncounter(partyId, settlementId);
        pendingStart = new PendingStart(
            request,
            payload.IsAutomaticRecovery,
            pendingLeavePartyId == 0 ? PendingStartState.Sent : PendingStartState.Queued);

#if DEBUG
        objectManager.TryGetHandle(payload.Settlement.Party?.MapEvent, out var battleHandle);
        Logger.Debug(
            "SettlementEncounterRecovery phase={Phase} automatic={Automatic} partyHandle={PartyHandle} settlementHandle={SettlementHandle} party={PartyStringId} settlement={SettlementStringId} battleHandle={BattleHandle}",
            pendingStart.State == PendingStartState.Sent ? "send" : "queued", payload.IsAutomaticRecovery,
            partyId, settlementId, payload.Party.StringId, payload.Settlement.StringId, battleHandle);
#endif
        if (pendingStart.State == PendingStartState.Sent)
            network.SendAll(request);
    }

    private void Handle(MessagePayload<EndSettlementEncounterAttempted> obj)
    {
        var payload = obj.What;

        if (!objectManager.TryGetHandleWithLogging(payload.Party, out var partyId)) return;

        if (pendingLeavePartyId != 0)
            return;

        pendingLeavePartyId = partyId;
        pendingLeaveType = payload.LeaveType;

        var message = new NetworkRequestEndSettlementEncounter(partyId, payload.LeaveType);

        network.SendAll(message);
    }

    private void Handle(MessagePayload<NetworkStartSettlementEncounter> obj)
    {
        var payload = obj.What;
        GameThread.RunSafe(() => HandleStartApproved(payload.PartyId, payload.SettlementId));
    }

    private void HandleStartApproved(uint partyId, uint settlementId)
    {
        if (!IsPendingStart(partyId, settlementId, PendingStartState.Sent))
            return;

#if DEBUG
        Logger.Debug("SettlementEncounterRecovery phase=approval-received partyHandle={PartyHandle} settlementHandle={SettlementHandle}",
            partyId, settlementId);
#endif
        pendingStart.State = PendingStartState.Approved;
        if (pendingLeavePartyId != 0)
            return;

        pendingStart = null;
        ApplySettlementEncounter(partyId, settlementId);
    }

    private void ApplySettlementEncounter(uint partyId, uint settlementId)
    {
        lastAutomaticRecovery = default;
        if (!objectManager.TryGetObjectWithLogging(partyId, out MobileParty party)) return;
        if (!objectManager.TryGetObjectWithLogging(settlementId, out Settlement settlement)) return;

        using (new AllowedThread())
        {
            settlementInterface.StartSettlementEncounter(party, settlement);

            if (ShouldShowRaidOccupiedMenu(party, settlement))
                GameMenu.SwitchToMenu("raid_occupied");
        }
#if DEBUG
        Logger.Debug(
            "SettlementEncounterRecovery phase=applied partyHandle={PartyHandle} settlementHandle={SettlementHandle} encounter={HasEncounter} currentSettlement={CurrentSettlement} partyBattle={HasPartyBattle}",
            partyId, settlementId, TaleWorlds.CampaignSystem.Campaign.Current?.PlayerEncounter != null,
            party.CurrentSettlement?.StringId, party.Party?.MapEvent != null);
#endif
    }

    private void Handle(MessagePayload<NetworkSettlementEncounterRejected> obj)
    {
        var payload = obj.What;
        GameThread.RunSafe(() =>
        {
            if (!IsPendingStart(payload.PartyId, payload.SettlementId, PendingStartState.Sent))
                return;

            // A rejected automatic recovery must not hold back the explicit entry that may follow it.
            if (!pendingStart.IsAutomaticRecovery)
                lastRejectedStart = (payload.PartyId, payload.SettlementId, Timestamp());
            pendingStart = null;
        });
    }

    // Compared in stopwatch ticks, because TimeSpan.FromSeconds rounds to milliseconds on .NET Framework.
    private static bool HasElapsed(long from, long to, TimeSpan span) =>
        to - from >= (long)(span.TotalSeconds * Stopwatch.Frequency);

    private bool IsPendingStart(uint partyId, uint settlementId, PendingStartState state) =>
        pendingStart != null &&
        pendingStart.State == state &&
        pendingStart.Request.PartyId == partyId &&
        pendingStart.Request.SettlementId == settlementId;

    private void Handle(MessagePayload<NetworkPartyLeftBattle> obj)
    {
        var partyId = obj.What.PartyId;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging<PartyBase>(partyId, out var party) && party == PartyBase.MainParty)
                lastAutomaticRecovery = default;
        });
    }

    private static bool ShouldShowRaidOccupiedMenu(MobileParty party, Settlement settlement)
    {
        if (party?.Party?.MapEvent != null)
            return false;

        return settlement?.Party?.MapEvent?.IsActiveSlowVillageRaid() == true;
    }

    private void Handle(MessagePayload<NetworkSettlementEncounterLeaveResult> obj)
    {
        var payload = obj.What;
        GameThread.RunSafe(() => HandleLeaveResult(payload));
    }

    private void HandleLeaveResult(NetworkSettlementEncounterLeaveResult result)
    {
        if (result.Outcome == SettlementEncounterLeaveOutcome.Suppressed)
        {
            HandleSuppressedLeave(result.PartyId);
            return;
        }

        HandleAppliedLeave(result.PartyId);
    }

    private void HandleSuppressedLeave(uint partyId)
    {
        if (pendingLeavePartyId != partyId)
            return;

        pendingLeavePartyId = 0;
        pendingLeaveType = SettlementLeaveType.Leave;
        if (pendingStart == null || pendingStart.State == PendingStartState.Sent)
            return;

        var start = pendingStart;
        if (start.State == PendingStartState.Queued)
        {
            start.State = PendingStartState.Sent;
#if DEBUG
            Logger.Debug("SettlementEncounterRecovery phase=send-deferred partyHandle={PartyHandle} settlementHandle={SettlementHandle}",
                start.Request.PartyId, start.Request.SettlementId);
#endif
            network.SendAll(start.Request);
            return;
        }

        pendingStart = null;
        ApplySettlementEncounter(start.Request.PartyId, start.Request.SettlementId);
    }

    private void HandleAppliedLeave(uint partyId)
    {
        bool resolvesPendingLeave = pendingLeavePartyId != 0;
        var leaveType = SettlementLeaveType.Leave;
        if (resolvesPendingLeave)
        {
            if (partyId != 0 && pendingLeavePartyId != partyId)
                return;

            leaveType = pendingLeaveType;
            pendingLeavePartyId = 0;
            pendingLeaveType = SettlementLeaveType.Leave;
            pendingStart = null;
        }

        if (!IsMainParty(partyId))
            return;

        lastAutomaticRecovery = default;
        if (!resolvesPendingLeave)
            pendingStart = null;

        using (new AllowedThread())
        {
            // The server's leave already cleared CurrentSettlement, so this is usually the encounter's settlement
            var leftSettlement = MobileParty.MainParty.CurrentSettlement ?? Settlement.CurrentSettlement;
            settlementInterface.EndSettlementEncounter(leaveType);

            if (leaveType == SettlementLeaveType.Ferry && leftSettlement != null)
                playerFerryInterface?.BoardLocally(leftSettlement);
        }
    }

    private bool IsMainParty(uint partyId)
    {
        var mainParty = MobileParty.MainParty;
        objectManager.TryGetHandle(mainParty, out var mainPartyId);
        return partyId == 0 || partyId == mainPartyId;
    }

    private void Handle(MessagePayload<NetworkPartyEnterSettlement> obj)
    {
        var payload = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(payload.PartyId, out MobileParty party)) return;
            if (!objectManager.TryGetObjectWithLogging(payload.SettlementId, out Settlement settlement)) return;

            using (new AllowedThread())
            {
                settlementInterface.PartyEnterSettlement(party, settlement);
            }
        });
    }

    private void Handle(MessagePayload<NetworkPartyLeaveSettlement> obj)
    {
        var payload = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(payload.PartyId, out MobileParty party)) return;

            using (new AllowedThread())
            {
                settlementInterface.PartyLeaveSettlement(party);
            }

            // Hideout flows that still use the encounter finish it themselves.
            if (hideoutEncounterHold.TryKeepThroughLeave(party))
                return;

            CloseStaleMainPartyEncounter(payload.PartyId);
        });
    }

    // A server-driven leave (unstuck, debug teleport) carries no leave reply, so the
    // client-requested path that closes the menu never runs. Without this the town menu
    // stays open on the old settlement and the next enter cannot open its own menu.
    private void CloseStaleMainPartyEncounter(uint partyId)
    {
        if (!IsMainParty(partyId))
            return;

        // A leave this client asked for is closed by its reply with the pending leave type, which a ferry needs to board
        if (pendingLeavePartyId != 0 && pendingLeavePartyId == partyId)
            return;

        lastAutomaticRecovery = default;
        if (PlayerEncounter.Current == null)
        {
            var party = MobileParty.MainParty;
            var menu = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
            if (party != null && party.CurrentSettlement == null && party.Party.MapEventSide == null &&
                party.BesiegerCamp == null && party.SiegeEvent == null &&
                Game.Current.GameStateManager.ActiveState is MapState &&
                (menu == "town_outside" || menu == "castle_outside" ||
                 menu == "siege_attacker_left" || menu == "siege_attacker_defeated"))
            {
                // Close settlement-only menus after the replicated leave.
                using (new AllowedThread()) GameMenu.ExitToLast();
            }
            return;
        }

        if (PlayerEncounter.EncounterSettlement == null)
            return;

        var battle = PlayerEncounter.Battle;
        // The server exits the town before the pending assault join arrives on this same queue.
        if (MobileParty.MainParty.MapEvent == null && PlayerEncounter.Current.IsJoinedBattle &&
            PlayerEncounter.Current.PlayerSide == BattleSideEnum.Attacker && battle?.IsSiegeAssault == true &&
            battle.MapEventSettlement == PlayerEncounter.EncounterSettlement)
            return;

        using (new AllowedThread())
        {
            settlementInterface.EndSettlementEncounter();
        }
    }

    private enum PendingStartState
    {
        Queued,
        Sent,
        Approved,
    }

    private sealed class PendingStart
    {
        public readonly NetworkRequestStartSettlementEncounter Request;
        public readonly bool IsAutomaticRecovery;
        public PendingStartState State;

        public PendingStart(NetworkRequestStartSettlementEncounter request, bool isAutomaticRecovery, PendingStartState state)
        {
            Request = request;
            IsAutomaticRecovery = isAutomaticRecovery;
            State = state;
        }
    }
}
