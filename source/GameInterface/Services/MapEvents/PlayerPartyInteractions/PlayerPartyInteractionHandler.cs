using Common;
using Common.Logging;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.Network.Messages;
using Common.Util;
using GameInterface.Localization;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.AnchorPoints.Interfaces;
using GameInterface.Services.BloodFeuds.Interfaces;
using GameInterface.Services.Clans;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.MapTracking;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using SandBox.View.Map;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ScreenSystem;
using Helpers;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using GameInterface.Services.Clans.Data;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal class PlayerPartyInteractionHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerPartyInteractionHandler>();

    // Parked, non-interactive campaign-map menus a player-party map conversation may safely open over: vanilla's
    // "Talk to the army leader" opens a map conversation straight from army_encounter. army_dispersed and
    // settlement menus (town/village) are deliberately excluded - they are handled elsewhere and out of scope here.
    private static readonly HashSet<string> BenignConversationMenuIds = new HashSet<string>
    {
        "army_wait",
        "army_wait_at_settlement",
        "army_encounter",
        "game_menu_army_talk_to_other_members",
    };

    private static readonly TimeSpan PvpRulesTickInterval = TimeSpan.FromSeconds(1);

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly ConversationPartyTracker conversationPartyTracker;
    private readonly INetworkConfig configuration;
    private readonly IPlayerPartyHostileEncounterService hostileEncounterService;
    private readonly IClanJoinRules clanJoinRules;
    private readonly IClanLeaveRules clanLeaveRules;
    private readonly IPlayerMarriageRules playerMarriageRules;
    private readonly IPlayerDivorceRules playerDivorceRules;
    private readonly IPlayerMapTracking mapTracking;
    private readonly PlayerPartyInteractionOutcomeHandler outcomeHandler;
    private readonly IPlayerPartyTradeContext trade;
    private readonly IPlayerPartyPvpRules pvpRules;
    private readonly IKingdomClanLimit kingdomClanLimit;
    private readonly ISendCoalescer sendCoalescer;

    private readonly ConcurrentDictionary<string, PlayerPartyInteractionSession> sessionsById = new ConcurrentDictionary<string, PlayerPartyInteractionSession>();
    private readonly ConcurrentDictionary<string, string> sessionsByPartyId = new ConcurrentDictionary<string, string>();
    private readonly object sessionGate = new object();
    private readonly HashSet<string> openedConversationSessionIds = new HashSet<string>();
    private readonly HashSet<string> endedInteractionSessionIds = new HashSet<string>();
    private readonly HashSet<string> hostileEncounterSessionIds = new HashSet<string>();
    // Player party id to the map event its close named; a null id closes any hostile encounter start of that party.
    private readonly Dictionary<string, string> closedHostileEncounterMapEventIds = new Dictionary<string, string>();
    private bool presentationTickRegistered;
    private readonly System.Threading.Timer pvpRulesTimer;
    private int isDisposed;

    internal Func<DateTime> UtcNow = () => DateTime.UtcNow;

    public PlayerPartyInteractionHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        ConversationPartyTracker conversationPartyTracker,
        INetworkConfig configuration,
        IPlayerPartyHostileEncounterService hostileEncounterService,
        IKingdomMembershipState kingdomMembershipState,
        IClanJoinRules clanJoinRules,
        IClanLeaveRules clanLeaveRules,
        IPlayerMarriageRules playerMarriageRules,
        IPlayerDivorceRules playerDivorceRules,
        IPlayerMapTracking mapTracking,
        IPlayerPartyTradeContext trade,
        IPlayerPartyPvpRules pvpRules,
        IKingdomClanLimit kingdomClanLimit,
        IExecutionCampaignBehaviorInterface executionInterface,
        IAnchorPointInterface anchorPointInterface,
        // Only the server container registers a send coalescer.
        ISendCoalescer sendCoalescer = null)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.conversationPartyTracker = conversationPartyTracker;
        this.configuration = configuration;
        this.hostileEncounterService = hostileEncounterService;
        this.clanJoinRules = clanJoinRules;
        this.clanLeaveRules = clanLeaveRules;
        this.playerMarriageRules = playerMarriageRules;
        this.playerDivorceRules = playerDivorceRules;
        this.mapTracking = mapTracking;
        this.trade = trade;
        this.pvpRules = pvpRules;
        this.kingdomClanLimit = kingdomClanLimit;
        this.sendCoalescer = sendCoalescer;
        outcomeHandler = new PlayerPartyInteractionOutcomeHandler(
            objectManager,
            kingdomMembershipState,
            clanJoinRules,
            clanLeaveRules,
            playerMarriageRules,
            playerDivorceRules,
            mapTracking,
            kingdomClanLimit,
            executionInterface,
            anchorPointInterface);

        messageBroker.Subscribe<NetworkPlayerPartyInteractionStarted>(Handle_NetworkPlayerPartyInteractionStarted);
        messageBroker.Subscribe<NetworkPlayerPartyInteractionState>(Handle_NetworkPlayerPartyInteractionState);
        messageBroker.Subscribe<NetworkSubmitPlayerPartyInteractionOption>(Handle_NetworkSubmitPlayerPartyInteractionOption);
        messageBroker.Subscribe<NetworkPlayerPartyInteractionShown>(Handle_NetworkPlayerPartyInteractionShown);
        messageBroker.Subscribe<NetworkPlayerPartyInteractionEnded>(Handle_NetworkPlayerPartyInteractionEnded);
        messageBroker.Subscribe<NetworkPlayerPartyInteractionDenied>(Handle_NetworkPlayerPartyInteractionDenied);
        messageBroker.Subscribe<NetworkPlayerPartyHostileEncounterStarted>(Handle_NetworkPlayerPartyHostileEncounterStarted);
        messageBroker.Subscribe<NetworkClosePvpEncounter>(Handle_NetworkClosePvpEncounter);
        messageBroker.Subscribe<PlayerPartyInteractionOptionSelected>(Handle_PlayerPartyInteractionOptionSelected);
        messageBroker.Subscribe<NetworkPlayerPartyTradeOfferUpdated>(Handle_NetworkPlayerPartyTradeOfferUpdated);
        messageBroker.Subscribe<NetworkPlayerPartyTradeAcceptChanged>(Handle_NetworkPlayerPartyTradeAcceptChanged);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<ModConfigApplied>(Handle_ModConfigApplied);

        if (ModInformation.IsServer)
            pvpRulesTimer = new System.Threading.Timer(_ => QueuePvpRulesTick(), null, PvpRulesTickInterval, PvpRulesTickInterval);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref isDisposed, 1);
        pvpRulesTimer?.Dispose();

        if (presentationTickRegistered && Campaign.Current != null)
            CampaignEvents.TickEvent.ClearListeners(this);

        messageBroker.Unsubscribe<NetworkPlayerPartyInteractionStarted>(Handle_NetworkPlayerPartyInteractionStarted);
        messageBroker.Unsubscribe<NetworkPlayerPartyInteractionState>(Handle_NetworkPlayerPartyInteractionState);
        messageBroker.Unsubscribe<NetworkSubmitPlayerPartyInteractionOption>(Handle_NetworkSubmitPlayerPartyInteractionOption);
        messageBroker.Unsubscribe<NetworkPlayerPartyInteractionShown>(Handle_NetworkPlayerPartyInteractionShown);
        messageBroker.Unsubscribe<NetworkPlayerPartyInteractionEnded>(Handle_NetworkPlayerPartyInteractionEnded);
        messageBroker.Unsubscribe<NetworkPlayerPartyInteractionDenied>(Handle_NetworkPlayerPartyInteractionDenied);
        messageBroker.Unsubscribe<NetworkPlayerPartyHostileEncounterStarted>(Handle_NetworkPlayerPartyHostileEncounterStarted);
        messageBroker.Unsubscribe<NetworkClosePvpEncounter>(Handle_NetworkClosePvpEncounter);
        messageBroker.Unsubscribe<PlayerPartyInteractionOptionSelected>(Handle_PlayerPartyInteractionOptionSelected);
        messageBroker.Unsubscribe<NetworkPlayerPartyTradeOfferUpdated>(Handle_NetworkPlayerPartyTradeOfferUpdated);
        messageBroker.Unsubscribe<NetworkPlayerPartyTradeAcceptChanged>(Handle_NetworkPlayerPartyTradeAcceptChanged);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<ModConfigApplied>(Handle_ModConfigApplied);

        // The dialog state is a process-wide static, not container state: a session that ends mid-dialog
        // would otherwise leave HasActiveState set after this handler's container is torn down, and
        // ConversationRequestHandler silently drops every conversation request while it is set.
        PlayerPartyInteractionDialogState.Clear();
    }

    public bool TryStartSession(
        NetPeer initiatorPeer,
        NetworkRequestConversation request,
        PartyBase initiatorParty,
        PartyBase responderParty)
    {
        if (ModInformation.IsClient) return false;

        PlayerPartyInteractionSession session;
        lock (sessionGate)
        {
            var existing = FindExistingSession(request.AttackerId) ?? FindExistingSession(request.DefenderId);
            if (existing != null)
            {
                if (!IsSamePair(existing, request.AttackerId, request.DefenderId))
                    network.Send(initiatorPeer, new NetworkPlayerPartyInteractionDenied(PlayerPartyInteractionDeniedReason.Busy));
                return false;
            }

            session = new PlayerPartyInteractionSession(
                Guid.NewGuid().ToString("N"),
                request.AttackerId,
                request.DefenderId,
                GetPartyName(initiatorParty, "Player"),
                GetPartyName(responderParty, "Player"),
                initiatorPeer,
                AreHostile(initiatorParty, responderParty));
            AddInitialOptions(session, initiatorParty, responderParty);
            if (!sessionsById.TryAdd(session.SessionId, session)) return false;
            sessionsByPartyId[session.InitiatorPartyId] = session.SessionId;
            sessionsByPartyId[session.ResponderPartyId] = session.SessionId;
            conversationPartyTracker.BeginPvpConversation(session.InitiatorPartyId, session.ResponderPartyId);
        }

        GameThread.RunSafe(() =>
        {
            HoldParty(initiatorParty.MobileParty);
            HoldParty(responderParty.MobileParty);
        }, context: "Hold player-party interaction parties");

        network.SendAll(new NetworkPlayerPartyInteractionStarted(
            session.SessionId,
            session.InitiatorPartyId,
            session.ResponderPartyId,
            session.InitiatorName,
            session.ResponderName));

        SendInitialStates(session);

        return true;
    }

    private void Handle_NetworkPlayerPartyInteractionStarted(MessagePayload<NetworkPlayerPartyInteractionStarted> payload)
    {
        if (ModInformation.IsServer) return;

        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!TryGetControlledSessionParty(message, out var myPartyId, out _)) return;

            closedHostileEncounterMapEventIds.Remove(message.InitiatorPartyId);
            closedHostileEncounterMapEventIds.Remove(message.ResponderPartyId);

            network.SendAll(new NetworkPlayerPartyInteractionShown(message.SessionId, myPartyId));
        }, context: "Confirm player-party interaction party");
    }

    private void Handle_NetworkPlayerPartyInteractionState(MessagePayload<NetworkPlayerPartyInteractionState> payload)
    {
        if (ModInformation.IsServer) return;

        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            if (endedInteractionSessionIds.Contains(message.SessionId)) return;
            if (!objectManager.TryGetObject<PartyBase>(message.PartyId, out var party)) return;
            if (party.MobileParty?.IsControlledByThisInstance() != true) return;

            PlayerPartyInteractionDialogState.Apply(message);
            EnsurePresentationTickListener();
            TryOpenPendingMapConversation();

            if (message.Phase == PlayerPartyInteractionPhase.TradeActive)
            {
                var localAccepted = message.IsInitiator ? message.InitiatorAcceptedTrade : message.ResponderAcceptedTrade;
                var remoteAccepted = message.IsInitiator ? message.ResponderAcceptedTrade : message.InitiatorAcceptedTrade;
                OpenTrade(message);
                trade.UpdateAcceptance(localAccepted, remoteAccepted);
            }
        }, context: "Apply player-party interaction state");
    }

    // The host can turn practice battles on or off while two players talk.
    private void Handle_ModConfigApplied(MessagePayload<ModConfigApplied> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (ModInformation.IsClient)
            {
                // The reason shown on a disabled option comes from the client's own copy of the setting.
                if (PlayerPartyInteractionDialogState.HasActiveState)
                    PlayerPartyInteractionDialogState.RefreshConversation();
                return;
            }

            foreach (var session in sessionsById.Values)
                UpdatePracticeBattleOption(session);
        }, context: nameof(Handle_ModConfigApplied));
    }

    private void UpdatePracticeBattleOption(PlayerPartyInteractionSession session)
    {
        if (!session.InitiatorOptions.Contains(PlayerPartyInteractionOption.PracticeBattle)) return;

        var canStart = CanStartPracticeBattle(session);
        if (canStart == session.InitiatorEnabledOptions.Contains(PlayerPartyInteractionOption.PracticeBattle)) return;

        if (canStart)
            session.InitiatorEnabledOptions.Add(PlayerPartyInteractionOption.PracticeBattle);
        else
            session.InitiatorEnabledOptions.Remove(PlayerPartyInteractionOption.PracticeBattle);
        if (session.Proposal != PlayerPartyInteractionProposal.None) return;

        // Sent without SendInitiatorState, which would restart the response timer.
        network.SendAll(CreateInitiatorState(session, PlayerPartyInteractionPhase.InitialOptions, PlayerPartyInteractionProposal.None,
            session.InitiatorOptions.ToArray(), session.InitiatorEnabledOptions.ToArray()));
    }

    private bool CanStartPracticeBattle(PlayerPartyInteractionSession session)
        => TryGetParties(session, out var initiatorParty, out var responderParty) &&
            hostileEncounterService.CanStartPracticeBattle(initiatorParty, responderParty);

    private void Handle_PlayerPartyInteractionOptionSelected(MessagePayload<PlayerPartyInteractionOptionSelected> payload)
    {
        if (ModInformation.IsServer) return;

        var message = payload.What;
        network.SendAll(new NetworkSubmitPlayerPartyInteractionOption(message.SessionId, message.Option, message.PartyId));
    }

    private void Handle_NetworkSubmitPlayerPartyInteractionOption(MessagePayload<NetworkSubmitPlayerPartyInteractionOption> payload)
    {
        if (ModInformation.IsClient) return;
        if (!(payload.Who is NetPeer peer)) return;

        var message = payload.What;
        GameThread.RunSafe(() => ProcessSubmittedOption(peer, message), context: nameof(Handle_NetworkSubmitPlayerPartyInteractionOption));
    }

    private void ProcessSubmittedOption(NetPeer peer, NetworkSubmitPlayerPartyInteractionOption message)
    {
        if (!sessionsById.TryGetValue(message.SessionId, out var session))
        {
            Logger.Warning(
                "[P2POptionTrace] Server ignored player-party dialog option for missing session; sessionId={SessionId} declaredPartyId={DeclaredPartyId} option={Option}",
                message.SessionId ?? "<none>",
                message.PartyId ?? "<none>",
                message.Option);
            return;
        }

        if (!TryGetSessionPartyId(session, peer, out var partyId))
        {
            Logger.Warning(
                "[P2POptionTrace] Server ignored player-party dialog option because peer did not match session; sessionId={SessionId} declaredPartyId={DeclaredPartyId} option={Option} initiatorPartyId={InitiatorPartyId} responderPartyId={ResponderPartyId}",
                message.SessionId ?? "<none>",
                message.PartyId ?? "<none>",
                message.Option,
                session.InitiatorPartyId,
                session.ResponderPartyId);
            return;
        }

        if (partyId == session.InitiatorPartyId)
        {
            HandleInitiatorOption(session, message.Option);
            return;
        }

        if (partyId == session.ResponderPartyId)
        {
            HandleResponderOption(session, message.Option);
            return;
        }
    }

    private void Handle_NetworkPlayerPartyInteractionShown(MessagePayload<NetworkPlayerPartyInteractionShown> payload)
    {
        if (ModInformation.IsClient) return;
        if (!(payload.Who is NetPeer peer)) return;

        var message = payload.What;
        if (!sessionsById.TryGetValue(message.SessionId, out var session)) return;

        if (message.PartyId == session.ResponderPartyId &&
            !ReferenceEquals(peer, session.InitiatorPeer) &&
            session.ResponderPeer == null)
            session.ResponderPeer = peer;
    }

    private void Handle_NetworkPlayerPartyInteractionEnded(MessagePayload<NetworkPlayerPartyInteractionEnded> payload)
    {
        if (ModInformation.IsServer) return;

        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            var isLocalInteraction = TryGetLocalInteractionParty(message, out var localParty);
            if (!isLocalInteraction && !IsCurrentLocalInteractionSession(message.SessionId)) return;

            endedInteractionSessionIds.Add(message.SessionId);
            PlayerPartyInteractionDialogState.Clear(message.SessionId);
            trade.End(message.SessionId);
            ShowOutcomeMessage(message.OutcomeType, message.TradeRefusedReason);
            var conversationWasOpened = openedConversationSessionIds.Remove(message.SessionId);

            var conversationManager = Campaign.Current?.ConversationManager;
            if (conversationWasOpened && conversationManager?.IsConversationInProgress == true)
                conversationManager.EndConversation();

            var battleOpened = hostileEncounterSessionIds.Remove(message.SessionId);
            // The server creates a practice battle before this outcome, so the party can already be in it. Closing the talk's
            // encounter then would finish or clear that battle, so the battle's own encounter replaces the talk instead.
            var battleReached = battleOpened || localParty?.MobileParty?.MapEvent != null;
            if (StartsBattle(message.OutcomeType) && battleReached) return;

            if (conversationWasOpened)
                CloseLocalPlayerPartyEncounter(localParty?.MobileParty);
            else
                ClearLocalPartyEngageOrder(localParty?.MobileParty);
        }, context: "End player-party interaction");
    }

    private void Handle_NetworkPlayerPartyInteractionDenied(MessagePayload<NetworkPlayerPartyInteractionDenied> payload)
    {
        if (ModInformation.IsServer) return;

        if (payload.What.Reason == PlayerPartyInteractionDeniedReason.Hostile)
            return;

        GameThread.RunSafe(
            ConversationPartyHold.ShowInteractionBlockedMessage,
            context: "Show player-party interaction denied");
    }

    private void Handle_NetworkPlayerPartyHostileEncounterStarted(MessagePayload<NetworkPlayerPartyHostileEncounterStarted> payload)
    {
        if (ModInformation.IsServer) return;

        var message = payload.What;
        GameThread.RunSafe(
            () => TryOpenHostileEncounter(message),
            context: "Open player-party hostile encounter");
    }

    private void Handle_NetworkClosePvpEncounter(MessagePayload<NetworkClosePvpEncounter> payload)
    {
        if (ModInformation.IsServer) return;

        GameThread.RunSafe(() =>
        {
            foreach (var partyId in payload.What.PartyIds ?? Array.Empty<string>())
                closedHostileEncounterMapEventIds[partyId] = payload.What.MapEventId;
        }, context: "Record closed player-party hostile encounter");
    }

    private void Handle_NetworkPlayerPartyTradeOfferUpdated(MessagePayload<NetworkPlayerPartyTradeOfferUpdated> payload)
    {
        if (ModInformation.IsClient)
        {
            var clientMessage = payload.What;
            GameThread.RunSafe(
                () => trade.ApplyOfferUpdate(clientMessage),
                context: "Apply player-party trade offer update");
            return;
        }

        if (!(payload.Who is NetPeer peer)) return;

        var message = payload.What;
        if (!sessionsById.TryGetValue(message.SessionId, out var session)) return;
        if (!TryGetSessionPartyId(session, peer, out var partyId)) return;

        var offeredPeace = message.OfferedPeace && CanOfferPeace(session, partyId);
        session.SetTradeOffer(
            partyId,
            message.OfferedItems,
            message.OfferedTroops,
            message.OfferedGold,
            message.OfferedFiefs,
            message.OfferedPrisoners,
            offeredPeace,
            message.OfferedMarriages,
            message.OfferedBloodFeudSettlement,
            message.OfferedShips);
        session.InitiatorAcceptedTrade = false;
        session.ResponderAcceptedTrade = false;
        var relayedOffer = new NetworkPlayerPartyTradeOfferUpdated(
            message.SessionId,
            partyId,
            message.OfferedItems,
            message.OfferedTroops,
            message.OfferedGold,
            message.OfferedFiefs,
            message.OfferedPrisoners,
            offeredPeace,
            message.OfferedMarriages,
            message.OfferedBloodFeudSettlement,
            message.OfferedShips);
        // Clients clear both acceptances when the offer arrives, so no trade state is sent for it.
        // ResponderPeer is always set here, because a trade only starts after the responder accepted it from that peer.
        network.Send(session.InitiatorPeer, relayedOffer);
        network.Send(session.ResponderPeer, relayedOffer);
    }

    private bool CanOfferPeace(PlayerPartyInteractionSession session, string partyId)
    {
        var otherPartyId = session.GetOtherPartyId(partyId);
        if (!objectManager.TryGetObject<PartyBase>(partyId, out var party)) return false;
        if (!objectManager.TryGetObject<PartyBase>(otherPartyId, out var otherParty)) return false;

        return PlayerPartyPeaceBarterable.CanOfferPeace(party, otherParty);
    }

    private void Handle_NetworkPlayerPartyTradeAcceptChanged(MessagePayload<NetworkPlayerPartyTradeAcceptChanged> payload)
    {
        if (ModInformation.IsClient) return;
        if (!(payload.Who is NetPeer peer)) return;

        var message = payload.What;
        if (!sessionsById.TryGetValue(message.SessionId, out var session)) return;
        if (!TryGetSessionPartyId(session, peer, out var partyId)) return;

        if (partyId == session.InitiatorPartyId)
            session.InitiatorAcceptedTrade = message.Accepted;
        else if (partyId == session.ResponderPartyId)
            session.ResponderAcceptedTrade = message.Accepted;
        else
            return;

        SendTradeStates(session);

        if (session.InitiatorAcceptedTrade && session.ResponderAcceptedTrade)
            EndSession(session, PlayerPartyInteractionOutcomeType.TradeAccepted);
    }

    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (ModInformation.IsClient) return;

        var peer = payload.What.PlayerId;
        foreach (var session in sessionsById.Values.ToArray())
        {
            if (session.InitiatorPeer == peer || session.ResponderPeer == peer)
                EndSession(session, PlayerPartyInteractionOutcomeType.Disconnected);
        }
    }

    private void HandleInitiatorOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (TryHandleInitiatorLeaveOption(session, option)) return;
        if (TryHandleWithdrawProposalOption(session, option)) return;
        if (TryHandleStopMapTrackingOption(session, option)) return;
        if (TryHandleClanDepartureOption(session, option)) return;
        if (TryHandleDivorceOption(session, option)) return;
        if (option == PlayerPartyInteractionOption.OfferServices) return;
        if (TryHandleInitiatorHostileDemandOption(session, option)) return;
        if (TryHandleInitiatorMercenaryOption(session, option)) return;

        HandleInitiatorProposalOption(session, option);
    }

    private bool TryHandleClanDepartureOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option != PlayerPartyInteractionOption.LeaveClan && option != PlayerPartyInteractionOption.RemoveFromClan)
            return false;
        if (!session.InitiatorEnabledOptions.Contains(option)) return true;

        EndSession(session, option == PlayerPartyInteractionOption.LeaveClan
            ? PlayerPartyInteractionOutcomeType.ClanLeft
            : PlayerPartyInteractionOutcomeType.ClanMemberRemoved,
            session.InitiatorPartyId);
        return true;
    }

    private bool TryHandleDivorceOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option != PlayerPartyInteractionOption.DivorceStayInClan && option != PlayerPartyInteractionOption.DivorceLeaveClan)
            return false;
        if (!session.InitiatorEnabledOptions.Contains(option)) return true;

        EndSession(session, option == PlayerPartyInteractionOption.DivorceLeaveClan
            ? PlayerPartyInteractionOutcomeType.DivorcedAndLeftClan
            : PlayerPartyInteractionOutcomeType.Divorced,
            session.InitiatorPartyId);
        return true;
    }

    private bool TryHandleStopMapTrackingOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option != PlayerPartyInteractionOption.StopMapTracking) return false;
        if (!session.InitiatorEnabledOptions.Contains(option)) return true;

        EndSession(session, PlayerPartyInteractionOutcomeType.MapTrackingStopped);
        return true;
    }

    private bool TryHandleInitiatorLeaveOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option != PlayerPartyInteractionOption.Leave) return false;

        if (session.Proposal == PlayerPartyInteractionProposal.HostileDemand && session.HostileDemandConfirmed)
            return true;

        EndSession(session, GetLeaveOutcome(session));
        return true;
    }

    // Separate from Leave because leaving an open trade still counts as declining it.
    private bool TryHandleWithdrawProposalOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option != PlayerPartyInteractionOption.WithdrawProposal) return false;
        if (session.Proposal == PlayerPartyInteractionProposal.None ||
            session.Proposal == PlayerPartyInteractionProposal.HostileDemand) return true;

        EndSession(session, PlayerPartyInteractionOutcomeType.ProposalWithdrawn);
        return true;
    }

    private bool TryHandleInitiatorHostileDemandOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        switch (option)
        {
            case PlayerPartyInteractionOption.HostileDemand:
                HandleHostileDemandSelected(session, option);
                return true;
            case PlayerPartyInteractionOption.ConfirmHostileDemand:
                HandleHostileDemandConfirmed(session);
                return true;
            case PlayerPartyInteractionOption.CancelHostileDemand:
                HandleHostileDemandCanceled(session);
                return true;
            default:
                return false;
        }
    }

    private bool TryHandleInitiatorMercenaryOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        switch (option)
        {
            case PlayerPartyInteractionOption.Mercenary:
                HandleMercenarySelected(session, option);
                return true;
            case PlayerPartyInteractionOption.ConfirmMercenary:
                HandleMercenaryConfirmed(session);
                return true;
            case PlayerPartyInteractionOption.CancelMercenary:
                HandleMercenaryCanceled(session);
                return true;
            default:
                return false;
        }
    }

    private void HandleMercenarySelected(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.None) return;
        if (!session.InitiatorEnabledOptions.Contains(option)) return;

        session.Proposal = PlayerPartyInteractionProposal.Mercenary;
        session.MercenaryConfirmed = false;
        SendInitiatorState(
            session,
            PlayerPartyInteractionPhase.MercenaryConfirm,
            session.Proposal,
            new[]
            {
            PlayerPartyInteractionOption.ConfirmMercenary,
            PlayerPartyInteractionOption.CancelMercenary,
            });
    }

    private void HandleMercenaryConfirmed(PlayerPartyInteractionSession session)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.Mercenary) return;
        if (session.MercenaryConfirmed) return;
        session.MercenaryConfirmed = true;

        SendInitiatorState(session, PlayerPartyInteractionPhase.WaitingForResponse, session.Proposal, Array.Empty<PlayerPartyInteractionOption>());
        SendResponderState(
            session,
            PlayerPartyInteractionPhase.ProposalPending,
            session.Proposal,
            new[]
            {
            PlayerPartyInteractionOption.AcceptProposal,
            PlayerPartyInteractionOption.DeclineProposal,
            PlayerPartyInteractionOption.Leave
            });
    }

    private void HandleMercenaryCanceled(PlayerPartyInteractionSession session)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.Mercenary) return;

        session.Proposal = PlayerPartyInteractionProposal.None;
        session.MercenaryConfirmed = false;
        SendInitiatorState(
            session,
            PlayerPartyInteractionPhase.OfferServices,
            PlayerPartyInteractionProposal.None,
            session.InitiatorOptions.ToArray(),
            session.InitiatorEnabledOptions.ToArray());
    }
    private void HandleHostileDemandSelected(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.None) return;
        if (!session.InitiatorEnabledOptions.Contains(option)) return;

        session.Proposal = PlayerPartyInteractionProposal.HostileDemand;
        session.HostileDemandConfirmed = false;
        SendInitiatorState(
            session,
            PlayerPartyInteractionPhase.HostileDemandConfirm,
            session.Proposal,
            new[]
            {
                PlayerPartyInteractionOption.ConfirmHostileDemand,
                PlayerPartyInteractionOption.CancelHostileDemand
            });
    }

    private void HandleHostileDemandConfirmed(PlayerPartyInteractionSession session)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.HostileDemand) return;
        if (session.HostileDemandConfirmed) return;

        session.HostileDemandConfirmed = true;
        SendInitiatorState(session, PlayerPartyInteractionPhase.WaitingForResponse, session.Proposal, Array.Empty<PlayerPartyInteractionOption>());
        SendResponderState(
            session,
            PlayerPartyInteractionPhase.HostileDemandPending,
            session.Proposal,
            new[]
            {
                PlayerPartyInteractionOption.RefuseHostileDemand,
                PlayerPartyInteractionOption.YieldHostileDemand
            });
    }

    private void HandleHostileDemandCanceled(PlayerPartyInteractionSession session)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.HostileDemand) return;
        if (session.HostileDemandConfirmed) return;

        EndSession(session, PlayerPartyInteractionOutcomeType.Left);
    }

    private void HandleInitiatorProposalOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (session.Proposal != PlayerPartyInteractionProposal.None) return;
        var proposal = ToProposal(option);
        if (proposal == PlayerPartyInteractionProposal.None) return;
        // A war, for one, may have started since the talk opened. The asker's dialogue already waits for an answer, so the talk ends.
        if (proposal == PlayerPartyInteractionProposal.PracticeBattle && !CanStartPracticeBattle(session))
        {
            EndSession(session, PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable);
            return;
        }

        if (!session.InitiatorEnabledOptions.Contains(option)) return;

        if (IsMarriageProposal(proposal) && !CanProposeMarriage(session, proposal))
        {
            EndSession(session, PlayerPartyInteractionOutcomeType.Rejected);
            return;
        }

        if (proposal == PlayerPartyInteractionProposal.JoinClan && !CanJoinClan(session))
        {
            EndSession(session, PlayerPartyInteractionOutcomeType.Rejected);
            return;
        }

        session.Proposal = proposal;
        SendInitiatorState(session, PlayerPartyInteractionPhase.WaitingForResponse, proposal, Array.Empty<PlayerPartyInteractionOption>());
        SendResponderState(
            session,
            PlayerPartyInteractionPhase.ProposalPending,
            proposal,
            new[]
            {
                PlayerPartyInteractionOption.AcceptProposal,
                PlayerPartyInteractionOption.DeclineProposal,
                PlayerPartyInteractionOption.Leave
            });
    }

    private void HandleResponderOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option)
    {
        if (option == PlayerPartyInteractionOption.YieldHostileDemand)
        {
            if (session.Proposal != PlayerPartyInteractionProposal.HostileDemand) return;
            if (!session.IsResponderTurn()) return;

            EndSession(session, PlayerPartyInteractionOutcomeType.HostileDemandYielded);
            return;
        }

        if (option == PlayerPartyInteractionOption.RefuseHostileDemand)
        {
            if (session.Proposal != PlayerPartyInteractionProposal.HostileDemand) return;
            if (!session.IsResponderTurn()) return;

            EndSession(session, PlayerPartyInteractionOutcomeType.HostileDemandAccepted);
            return;
        }

        if (option == PlayerPartyInteractionOption.Leave)
        {
            if (session.Proposal == PlayerPartyInteractionProposal.HostileDemand && session.HostileDemandConfirmed)
                return;
            // pvpBlockLeave took Leave out of what the responder was shown, so the server doesn't take it either.
            if (session.IsLeaveHidden)
            {
                Logger.Warning("Ignored Leave from a responder whose options have no Leave. SessionId={SessionId}", session.SessionId);
                return;
            }

            EndSession(session, GetLeaveOutcome(session));
            return;
        }

        if (option == PlayerPartyInteractionOption.DeclineProposal)
        {
            if (!session.IsResponderTurn()) return;

            EndSession(session, GetDeclinedOutcome(session.Proposal));
            return;
        }

        if (option != PlayerPartyInteractionOption.AcceptProposal) return;
        if (!session.IsResponderTurn()) return;

        if (IsMarriageProposal(session.Proposal))
        {
            EndSession(session, PlayerPartyInteractionOutcomeType.MarriageAccepted);
            return;
        }

        if (session.Proposal == PlayerPartyInteractionProposal.JoinClan && !CanJoinClan(session))
        {
            EndSession(session, PlayerPartyInteractionOutcomeType.Rejected);
            return;
        }

        if (session.Proposal == PlayerPartyInteractionProposal.Trade)
        {
            session.InitiatorAcceptedTrade = false;
            session.ResponderAcceptedTrade = false;
            // Clients build the barter screen from their replicated rosters, so this tick's roster deltas go out first.
            sendCoalescer?.Flush(network);
            SendTradeStates(session);
            return;
        }

        EndSession(session, GetAcceptedOutcome(session.Proposal));
    }

    private void SendInitialStates(PlayerPartyInteractionSession session)
    {
        SendInitiatorState(
            session,
            PlayerPartyInteractionPhase.InitialOptions,
            PlayerPartyInteractionProposal.None,
            session.InitiatorOptions.ToArray(),
            session.InitiatorEnabledOptions.ToArray());

        SendResponderState(
            session,
            PlayerPartyInteractionPhase.WaitingForProposal,
            PlayerPartyInteractionProposal.None,
            new[] { PlayerPartyInteractionOption.Leave });
    }

    private bool CanProposeMarriage(PlayerPartyInteractionSession session, PlayerPartyInteractionProposal proposal)
    {
        if (session.IsHostile || !TryGetParties(session, out var initiatorParty, out var responderParty)) return false;

        return playerMarriageRules.CanMarry(initiatorParty.LeaderHero, responderParty.LeaderHero) &&
            playerMarriageRules.GetClanJoinUnavailableReason(initiatorParty.LeaderHero, responderParty.LeaderHero,
                proposal == PlayerPartyInteractionProposal.MatrilinealMarriage) == ClanJoinUnavailableReason.None;
    }

    private static bool IsMarriageProposal(PlayerPartyInteractionProposal proposal)
        => proposal == PlayerPartyInteractionProposal.PatrilinealMarriage ||
           proposal == PlayerPartyInteractionProposal.MatrilinealMarriage;

    // Only the two traders show the barter screen, and offers already reached them in order, so a trade state only carries the acceptances.
    private void SendTradeStates(PlayerPartyInteractionSession session)
    {
        var options = Array.Empty<PlayerPartyInteractionOption>();

        session.RecordResponderState(PlayerPartyInteractionPhase.TradeActive, session.Proposal, options, options);
        network.Send(session.InitiatorPeer, CreateInitiatorState(session, PlayerPartyInteractionPhase.TradeActive, session.Proposal, options));
        network.Send(session.ResponderPeer, CreateResponderState(session, PlayerPartyInteractionPhase.TradeActive, session.Proposal, options));
    }

    private void SendInitiatorState(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionPhase phase,
        PlayerPartyInteractionProposal proposal,
        PlayerPartyInteractionOption[] options,
        PlayerPartyInteractionOption[] enabledOptions = null)
    {
        session.StateChangedUtc = UtcNow();
        network.SendAll(CreateInitiatorState(session, phase, proposal, options, enabledOptions));
    }

    private void SendResponderState(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionPhase phase,
        PlayerPartyInteractionProposal proposal,
        PlayerPartyInteractionOption[] options,
        PlayerPartyInteractionOption[] enabledOptions = null)
    {
        enabledOptions ??= options;
        session.StateChangedUtc = UtcNow();
        session.RecordResponderState(phase, proposal, options, enabledOptions);

        session.IsLeaveHidden = options.Contains(PlayerPartyInteractionOption.Leave) &&
            pvpRules.CanBlockLeave(session, ModConfigProvider.ModOptions) && IsAtWarNow(session);
        if (session.IsLeaveHidden)
        {
            options = options.Where(option => option != PlayerPartyInteractionOption.Leave).ToArray();
            enabledOptions = enabledOptions.Where(option => option != PlayerPartyInteractionOption.Leave).ToArray();
        }

        network.SendAll(CreateResponderState(session, phase, proposal, options, enabledOptions));
    }

    // Asked again each time, so peace made during the meeting counts.
    private bool IsAtWarNow(PlayerPartyInteractionSession session)
        => TryGetParties(session, out var initiatorParty, out var responderParty) &&
           AreHostile(initiatorParty, responderParty);

    private bool TryGetParties(PlayerPartyInteractionSession session, out PartyBase initiatorParty, out PartyBase responderParty)
    {
        responderParty = null;
        return objectManager.TryGetObjectWithLogging(session.InitiatorPartyId, out initiatorParty) &&
               objectManager.TryGetObjectWithLogging(session.ResponderPartyId, out responderParty);
    }

    private void QueuePvpRulesTick()
    {
        if (Volatile.Read(ref isDisposed) != 0 || sessionsById.IsEmpty) return;
        if (!GameThread.Instance.IsInitialized) return;

        if (!pvpRules.IsEnabled(ModConfigProvider.ModOptions)) return;

        // Read before queueing, so an answer queued behind this tick on a stalled game thread is still on time.
        var utcNow = UtcNow();
        GameThread.RunSafe(
            () =>
            {
                if (Volatile.Read(ref isDisposed) == 0)
                    CheckPvpRules(utcNow);
            },
            context: nameof(CheckPvpRules));
    }

    /// <summary>
    /// [Server, game thread] Ends meetings whose party no longer resolves, gives Leave back to responders who made
    /// peace during the meeting, and otherwise ends meetings nobody answered in time.
    /// </summary>
    internal void CheckPvpRules(DateTime utcNow)
    {
        var modOptions = ModConfigProvider.ModOptions;
        foreach (var session in sessionsById.Values.ToArray())
        {
            // A party that no longer resolves can never answer, so the meeting ends instead of the miss reading as peace.
            if (!TryGetParties(session, out var initiatorParty, out var responderParty))
            {
                Logger.Information(
                    "Ended player-party interaction because a party no longer resolves. SessionId={SessionId}, Outcome={Outcome}",
                    session.SessionId, PlayerPartyInteractionOutcomeType.Left);
                EndSession(session, PlayerPartyInteractionOutcomeType.Left);
                continue;
            }

            var atWar = AreHostile(initiatorParty, responderParty);
            if (!RestoreLeaveAfterPeace(session, modOptions, atWar))
                EndIfUnanswered(session, utcNow, modOptions, atWar);
        }
    }

    // Peace sends no new state, so the hidden Leave goes back from here. Returns whether the state was sent again,
    // which also restarts the session's clock.
    private bool RestoreLeaveAfterPeace(PlayerPartyInteractionSession session, ModOptions modOptions, bool atWar)
    {
        if (!session.IsLeaveHidden) return false;
        if (pvpRules.CanBlockLeave(session, modOptions) && atWar) return false;

        SendResponderState(
            session,
            session.LastResponderPhase,
            session.LastResponderProposal,
            session.LastResponderOptions.ToArray(),
            session.LastResponderEnabledOptions.ToArray());
        return true;
    }

    private void EndIfUnanswered(PlayerPartyInteractionSession session, DateTime utcNow, ModOptions modOptions, bool atWar)
    {
        var idleSeconds = pvpRules.GetIdleSeconds(session, modOptions);
        if (idleSeconds == 0) return;
        if (utcNow - session.StateChangedUtc < TimeSpan.FromSeconds(idleSeconds)) return;

        var outcome = pvpRules.GetTimeoutOutcome(session, atWar);
        Logger.Information(
            "Ended player-party interaction nobody answered for {Seconds} seconds. SessionId={SessionId}, Outcome={Outcome}",
            idleSeconds, session.SessionId, outcome);
        EndSession(session, outcome);
    }

    // Builds the dialog state the initiator's client shows.
    private static NetworkPlayerPartyInteractionState CreateInitiatorState(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionPhase phase,
        PlayerPartyInteractionProposal proposal,
        PlayerPartyInteractionOption[] options,
        PlayerPartyInteractionOption[] enabledOptions = null)
        => new NetworkPlayerPartyInteractionState(
            session.SessionId,
            session.InitiatorPartyId,
            session.ResponderPartyId,
            session.ResponderName,
            phase,
            proposal,
            options,
            true,
            session.MercenaryAwardMultiplier,
            session.InitiatorAcceptedTrade,
            session.ResponderAcceptedTrade,
            enabledOptions,
            session.IsHostile,
            session.VassalUnavailableReason,
            session.MercenaryUnavailableReason,
            session.ClanJoinUnavailableReason,
            session.PatrilinealMarriageUnavailableReason,
            session.MatrilinealMarriageUnavailableReason);

    // Builds the dialog state the responder's client shows.
    private static NetworkPlayerPartyInteractionState CreateResponderState(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionPhase phase,
        PlayerPartyInteractionProposal proposal,
        PlayerPartyInteractionOption[] options,
        PlayerPartyInteractionOption[] enabledOptions = null)
        => new NetworkPlayerPartyInteractionState(
            session.SessionId,
            session.ResponderPartyId,
            session.InitiatorPartyId,
            session.InitiatorName,
            phase,
            proposal,
            options,
            false,
            session.MercenaryAwardMultiplier,
            session.InitiatorAcceptedTrade,
            session.ResponderAcceptedTrade,
            enabledOptions,
            session.IsHostile,
            session.VassalUnavailableReason,
            session.MercenaryUnavailableReason,
            session.ClanJoinUnavailableReason);

    private void EndSession(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionOutcomeType outcomeType,
        string actorPartyId = null)
    {
        lock (sessionGate)
        {
            if (!sessionsById.TryRemove(session.SessionId, out _)) return;

            sessionsByPartyId.TryRemove(session.InitiatorPartyId, out _);
            sessionsByPartyId.TryRemove(session.ResponderPartyId, out _);
            conversationPartyTracker.EndPvpConversation(session.InitiatorPartyId);
        }

        var outcome = new PlayerPartyInteractionOutcome(session, outcomeType, actorPartyId);
        var applied = outcomeHandler.Handle(outcome, out var tradeRefusedReason);
        var finalOutcomeType = applied ? outcomeType : GetFailedOutcome(outcomeType, session.Proposal);
        if (finalOutcomeType == PlayerPartyInteractionOutcomeType.PracticeBattleAccepted)
        {
            StartPracticeBattle(session);
            return;
        }

        SendEnded(session, finalOutcomeType, tradeRefusedReason);

        if (finalOutcomeType == PlayerPartyInteractionOutcomeType.HostileDemandAccepted ||
            finalOutcomeType == PlayerPartyInteractionOutcomeType.HostileDemandYielded)
        {
            hostileEncounterService.TryStartHostileEncounter(
                session.SessionId,
                session.InitiatorPartyId,
                session.ResponderPartyId,
                finalOutcomeType == PlayerPartyInteractionOutcomeType.HostileDemandYielded);
        }
    }

    // Creates the battle before the outcome is sent, so a failed start is reported as unavailable.
    private void StartPracticeBattle(PlayerPartyInteractionSession session)
    {
        string mapEventId = null;
        try
        {
            hostileEncounterService.TryPreparePracticeBattle(
                session.SessionId, session.InitiatorPartyId, session.ResponderPartyId, out mapEventId);
        }
        finally
        {
            // Also after an exception, because the session is gone and both players still wait in the talk.
            SendEnded(session, mapEventId != null
                ? PlayerPartyInteractionOutcomeType.PracticeBattleAccepted
                : PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable);
        }

        if (mapEventId != null)
            hostileEncounterService.SendPracticeBattleStarted(
                session.SessionId, session.InitiatorPartyId, session.ResponderPartyId, mapEventId);
    }

    private void SendEnded(PlayerPartyInteractionSession session, PlayerPartyInteractionOutcomeType outcomeType,
        PlayerPartyTradeRefusedReason tradeRefusedReason = PlayerPartyTradeRefusedReason.None)
        => network.SendAll(new NetworkPlayerPartyInteractionEnded(
            session.SessionId,
            session.InitiatorPartyId,
            session.ResponderPartyId,
            outcomeType,
            tradeRefusedReason));

    // Outcomes after which the server tries to open a battle between the two players: a demand's battle is created after
    // the outcome is sent, a practice battle's before it.
    internal static bool StartsBattle(PlayerPartyInteractionOutcomeType outcomeType)
        => outcomeType == PlayerPartyInteractionOutcomeType.HostileDemandAccepted ||
           outcomeType == PlayerPartyInteractionOutcomeType.PracticeBattleAccepted;

    private void AddInitialOptions(PlayerPartyInteractionSession session, PartyBase initiatorParty, PartyBase responderParty)
    {
        foreach (var (option, enabled) in GetClanDepartureOptions(initiatorParty.LeaderHero, responderParty.LeaderHero)
                     .Concat(GetDivorceOptions(initiatorParty.LeaderHero, responderParty.LeaderHero)))
            AddInitiatorOption(session, option, enabled);

        AddInitiatorOption(session, PlayerPartyInteractionOption.TradeProposal, enabled: true);
        AddInitiatorOption(session, mapTracking.AreTracking(initiatorParty.MobileParty, responderParty.MobileParty)
            ? PlayerPartyInteractionOption.StopMapTracking
            : PlayerPartyInteractionOption.RequestMapTracking, enabled: true);
        if (ModConfigProvider.ModOptions.CoopClansEnabled &&
            playerMarriageRules.CanMarry(initiatorParty.LeaderHero, responderParty.LeaderHero))
        {
            AddInitiatorOption(session, PlayerPartyInteractionOption.ProposeMarriage, !session.IsHostile);
            session.PatrilinealMarriageUnavailableReason = playerMarriageRules.GetClanJoinUnavailableReason(
                initiatorParty.LeaderHero, responderParty.LeaderHero, matrilineal: false);
            session.MatrilinealMarriageUnavailableReason = playerMarriageRules.GetClanJoinUnavailableReason(
                initiatorParty.LeaderHero, responderParty.LeaderHero, matrilineal: true);
            AddInitiatorOption(session, PlayerPartyInteractionOption.PatrilinealMarriage,
                CanProposeMarriage(session, PlayerPartyInteractionProposal.PatrilinealMarriage));
            AddInitiatorOption(session, PlayerPartyInteractionOption.MatrilinealMarriage,
                CanProposeMarriage(session, PlayerPartyInteractionProposal.MatrilinealMarriage));
        }
        AddInitiatorOption(session, PlayerPartyInteractionOption.HostileDemand, hostileEncounterService.CanStartHostileEncounter(initiatorParty, responderParty));
        // Between enemies a battle is a real one, so practice is not offered at all. While the host has it turned off the
        // option stays, disabled, so the client can say so.
        if (!session.IsHostile)
            AddInitiatorOption(session, PlayerPartyInteractionOption.PracticeBattle, hostileEncounterService.CanStartPracticeBattle(initiatorParty, responderParty));
        session.ClanJoinUnavailableReason = clanJoinRules.GetUnavailableReason(initiatorParty.LeaderHero, responderParty.LeaderHero);
        if (session.ClanJoinUnavailableReason != ClanJoinUnavailableReason.MissingClan &&
            session.ClanJoinUnavailableReason != ClanJoinUnavailableReason.SameClan)
        {
            var servicesAvailable = !session.IsHostile;
            AddInitiatorOption(session, PlayerPartyInteractionOption.OfferServices, servicesAvailable);
            if (ModConfigProvider.ModOptions.CoopClansEnabled)
                AddInitiatorOption(session, PlayerPartyInteractionOption.JoinClan,
                    servicesAvailable && session.ClanJoinUnavailableReason == ClanJoinUnavailableReason.None);
            var vassalAvailable = IsVassalServiceAvailable(initiatorParty, responderParty, out var vassalUnavailableReason);
            var mercenaryAvailable = IsMercenaryAvailable(initiatorParty, responderParty, out var mercenaryUnavailableReason);
            session.VassalUnavailableReason = vassalUnavailableReason;
            session.MercenaryUnavailableReason = mercenaryUnavailableReason;
            session.MercenaryAwardMultiplier = mercenaryAvailable
                ? GetMercenaryAwardMultiplier(initiatorParty.LeaderHero?.Clan, responderParty.LeaderHero?.Clan?.Kingdom)
                : 0;
            session.TargetKingdom = responderParty.LeaderHero?.Clan?.Kingdom;
            AddInitiatorOption(session, PlayerPartyInteractionOption.Vassal, servicesAvailable && vassalAvailable);
            AddInitiatorOption(session, PlayerPartyInteractionOption.Mercenary, servicesAvailable && mercenaryAvailable);
        }
        AddInitiatorOption(session, PlayerPartyInteractionOption.Leave, enabled: true);
    }

    private bool CanJoinClan(PlayerPartyInteractionSession session)
    {
        if (!TryGetParties(session, out var initiatorParty, out var responderParty)) return false;

        return clanJoinRules.GetUnavailableReason(initiatorParty.LeaderHero, responderParty.LeaderHero) == ClanJoinUnavailableReason.None;
    }

    // A departure blocked only by a pregnancy is still offered, disabled, so the client can explain why.
    private IEnumerable<(PlayerPartyInteractionOption Option, bool Enabled)> GetClanDepartureOptions(Hero actor, Hero other)
    {
        if (actor?.Clan == null || actor.Clan != other?.Clan) yield break;
        if (clanLeaveRules.CanLeave(actor))
            yield return (PlayerPartyInteractionOption.LeaveClan, !clanLeaveRules.AreExpectingChild(actor, actor.Clan.Leader));
        if (clanLeaveRules.CanRemove(actor, other))
            yield return (PlayerPartyInteractionOption.RemoveFromClan, !clanLeaveRules.AreExpectingChild(other, actor));
    }

    private IEnumerable<(PlayerPartyInteractionOption Option, bool Enabled)> GetDivorceOptions(Hero actor, Hero spouse)
    {
        if (!playerDivorceRules.CanDivorce(actor, spouse)) yield break;
        yield return (PlayerPartyInteractionOption.ProposeDivorce, true);
        yield return (PlayerPartyInteractionOption.DivorceStayInClan, true);
        if (playerDivorceRules.CanLeaveClan(actor, spouse))
            yield return (PlayerPartyInteractionOption.DivorceLeaveClan, !clanLeaveRules.AreExpectingChild(actor, spouse));
    }

    private static int GetMercenaryAwardMultiplier(Clan mercenaryClan, Kingdom kingdom)
    {
        int num = Campaign.Current.Models.MinorFactionsModel.GetMercenaryAwardFactorToJoinKingdom(mercenaryClan, kingdom, false);
        if (mercenaryClan.IsUnderMercenaryService)
        {
            num = num * 3 / 2;
        }
        return num;
    }
    private static void AddInitiatorOption(PlayerPartyInteractionSession session, PlayerPartyInteractionOption option, bool enabled)
    {
        session.InitiatorOptions.Add(option);
        if (enabled)
            session.InitiatorEnabledOptions.Add(option);
    }

    private bool IsVassalServiceAvailable(
        PartyBase initiatorParty,
        PartyBase responderParty,
        out PlayerPartyInteractionVassalUnavailableReason unavailableReason)
    {
        var initiatorClan = initiatorParty.LeaderHero?.Clan ?? initiatorParty.MobileParty?.ActualClan;
        var responderHero = responderParty.LeaderHero;
        var responderKingdom = responderHero?.Clan?.Kingdom;

        if (responderHero?.IsKingdomLeader != true || responderKingdom?.RulingClan != responderHero.Clan)
        {
            unavailableReason = PlayerPartyInteractionVassalUnavailableReason.TargetIsNotKingdomLeader;
            return false;
        }

        if (initiatorClan == null)
        {
            unavailableReason = PlayerPartyInteractionVassalUnavailableReason.InitiatorHasNoClan;
            return false;
        }

        if (initiatorClan.Kingdom != null && !initiatorClan.IsUnderMercenaryService)
        {
            unavailableReason = PlayerPartyInteractionVassalUnavailableReason.InitiatorIsInKingdom;
            return false;
        }

        if (initiatorClan.Tier < Campaign.Current.Models.ClanTierModel.VassalEligibleTier)
        {
            unavailableReason = PlayerPartyInteractionVassalUnavailableReason.InitiatorClanTierTooLow;
            return false;
        }

        if (kingdomClanLimit.RefusesJoin(initiatorClan, responderKingdom, asMercenary: false, ModConfigProvider.ModOptions))
        {
            unavailableReason = PlayerPartyInteractionVassalUnavailableReason.KingdomFull;
            return false;
        }

        unavailableReason = PlayerPartyInteractionVassalUnavailableReason.None;
        return true;
    }

    private bool IsMercenaryAvailable(
        PartyBase initiatorParty,
        PartyBase responderParty,
        out PlayerPartyInteractionMercenaryUnavailableReason unavailableReason)
    {
        var initiatorClan = initiatorParty.LeaderHero?.Clan ?? initiatorParty.MobileParty?.ActualClan;
        var responderHero = responderParty.LeaderHero;
        var targetKingdom = responderHero?.Clan?.Kingdom;

        if (initiatorClan == null)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.InitiatorHasNoClan;
            return false;
        }

        if (initiatorClan.Leader != initiatorParty.LeaderHero)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.InitiatorIsNotClanLeader;
            return false;
        }

        if (initiatorClan.Tier < Campaign.Current.Models.ClanTierModel.MercenaryEligibleTier)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow;
            return false;
        }

        if (initiatorClan.IsUnderMercenaryService && initiatorClan.Kingdom == targetKingdom)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.AlreadyMercenaryForThisKingdom;
            return false;
        }

        if (!initiatorClan.Settlements.IsEmpty<Settlement>())
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanHasSettlement;
            return false;
        }

        if (initiatorParty.LeaderHero.GetRelation(responderHero) < (float)Campaign.Current.Models.DiplomacyModel.MinimumRelationWithConversationCharacterToJoinKingdom)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.NotEnoughRelation;
            return false;
        }

        if (initiatorClan.MapFaction.IsKingdomFaction && !initiatorClan.IsUnderMercenaryService)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.ClanIsInKingdom;
            return false;
        }

        if (targetKingdom == null)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.TargetHasNoKingdom;
            return false;
        }

        if (initiatorClan.IsAtWarWith(targetKingdom))
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.IsAtWarWithTarget;
            return false;
        }

        List<IFaction> playerwars = new List<IFaction>();
        List<IFaction> warsOfFactionToJoin = new List<IFaction>();
        float strengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom = Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(targetKingdom);
        foreach (var kingdom in Kingdom.All)
        {
            if (initiatorClan.MapFaction.IsAtWarWith(kingdom) && kingdom.CurrentTotalStrength > strengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom)
            {
                playerwars.Add(kingdom);
            }
            if (targetKingdom.IsAtWarWith(kingdom))
            {
                warsOfFactionToJoin.Add(kingdom);
            }
        }
        if (warsOfFactionToJoin.Intersect(playerwars).Count<IFaction>() != playerwars.Count)
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.IncompatibleWars;
            return false;
        }

        if (kingdomClanLimit.RefusesJoin(initiatorClan, targetKingdom, asMercenary: true, ModConfigProvider.ModOptions))
        {
            unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.KingdomFull;
            return false;
        }

        unavailableReason = PlayerPartyInteractionMercenaryUnavailableReason.None;
        return true;
    }

    private static PlayerPartyInteractionProposal ToProposal(PlayerPartyInteractionOption option)
    {
        switch (option)
        {
            case PlayerPartyInteractionOption.TradeProposal:
                return PlayerPartyInteractionProposal.Trade;
            case PlayerPartyInteractionOption.JoinClan:
                return PlayerPartyInteractionProposal.JoinClan;
            case PlayerPartyInteractionOption.Vassal:
                return PlayerPartyInteractionProposal.Vassal;
            case PlayerPartyInteractionOption.Mercenary:
                return PlayerPartyInteractionProposal.Mercenary;
            case PlayerPartyInteractionOption.HostileDemand:
                return PlayerPartyInteractionProposal.HostileDemand;
            case PlayerPartyInteractionOption.PatrilinealMarriage:
                return PlayerPartyInteractionProposal.PatrilinealMarriage;
            case PlayerPartyInteractionOption.MatrilinealMarriage:
                return PlayerPartyInteractionProposal.MatrilinealMarriage;
            case PlayerPartyInteractionOption.RequestMapTracking:
                return PlayerPartyInteractionProposal.MapTracking;
            case PlayerPartyInteractionOption.PracticeBattle:
                return PlayerPartyInteractionProposal.PracticeBattle;
            default:
                return PlayerPartyInteractionProposal.None;
        }
    }

    private static PlayerPartyInteractionOutcomeType GetAcceptedOutcome(PlayerPartyInteractionProposal proposal)
    {
        switch (proposal)
        {
            case PlayerPartyInteractionProposal.JoinClan:
                return PlayerPartyInteractionOutcomeType.ClanJoinAccepted;
            case PlayerPartyInteractionProposal.Vassal:
                return PlayerPartyInteractionOutcomeType.VassalAccepted;
            case PlayerPartyInteractionProposal.Mercenary:
                return PlayerPartyInteractionOutcomeType.MercenaryAccepted;
            case PlayerPartyInteractionProposal.MapTracking:
                return PlayerPartyInteractionOutcomeType.MapTrackingAccepted;
            case PlayerPartyInteractionProposal.PracticeBattle:
                return PlayerPartyInteractionOutcomeType.PracticeBattleAccepted;
            default:
                return PlayerPartyInteractionOutcomeType.None;
        }
    }

    private static PlayerPartyInteractionOutcomeType GetDeclinedOutcome(PlayerPartyInteractionProposal proposal)
    {
        switch (proposal)
        {
            case PlayerPartyInteractionProposal.Trade:
                return PlayerPartyInteractionOutcomeType.TradeDeclined;
            case PlayerPartyInteractionProposal.JoinClan:
                return PlayerPartyInteractionOutcomeType.ClanJoinDeclined;
            case PlayerPartyInteractionProposal.Vassal:
                return PlayerPartyInteractionOutcomeType.VassalDeclined;
            case PlayerPartyInteractionProposal.PatrilinealMarriage:
            case PlayerPartyInteractionProposal.MatrilinealMarriage:
                return PlayerPartyInteractionOutcomeType.MarriageDeclined;
            case PlayerPartyInteractionProposal.Mercenary:
                return PlayerPartyInteractionOutcomeType.MercenaryDeclined;
            case PlayerPartyInteractionProposal.MapTracking:
                return PlayerPartyInteractionOutcomeType.MapTrackingDeclined;
            case PlayerPartyInteractionProposal.PracticeBattle:
                return PlayerPartyInteractionOutcomeType.PracticeBattleDeclined;
            default:
                return PlayerPartyInteractionOutcomeType.None;
        }
    }

    private static PlayerPartyInteractionOutcomeType GetFailedOutcome(
        PlayerPartyInteractionOutcomeType outcomeType,
        PlayerPartyInteractionProposal proposal)
    {
        if (outcomeType == PlayerPartyInteractionOutcomeType.ClanLeft ||
            outcomeType == PlayerPartyInteractionOutcomeType.ClanMemberRemoved ||
            outcomeType == PlayerPartyInteractionOutcomeType.Divorced ||
            outcomeType == PlayerPartyInteractionOutcomeType.DivorcedAndLeftClan)
            return PlayerPartyInteractionOutcomeType.Rejected;

        return GetDeclinedOutcome(proposal);
    }

    private static PlayerPartyInteractionOutcomeType GetLeaveOutcome(PlayerPartyInteractionSession session)
    {
        if (session?.Proposal == PlayerPartyInteractionProposal.Trade)
            return PlayerPartyInteractionOutcomeType.TradeDeclined;

        return PlayerPartyInteractionOutcomeType.Left;
    }

    // Tells the local player how the interaction ended.
    private static void ShowOutcomeMessage(PlayerPartyInteractionOutcomeType outcomeType, PlayerPartyTradeRefusedReason tradeRefusedReason)
    {
        var message = GetTradeRefusalMessage(tradeRefusedReason) ?? GetOutcomeMessage(outcomeType);
        if (message == null) return;

        InformationText.Show(message);
    }

    // Why the server refused a trade both players accepted, or null when it didn't.
    private static TextObject GetTradeRefusalMessage(PlayerPartyTradeRefusedReason tradeRefusedReason)
    {
        switch (tradeRefusedReason)
        {
            case PlayerPartyTradeRefusedReason.PartyMissing:
                return GameTexts.FindText("str_coop_player_trade_refused_party_missing");
            case PlayerPartyTradeRefusedReason.LastShipAtSea:
                return GameTexts.FindText("str_coop_player_trade_refused_last_ship_at_sea");
            case PlayerPartyTradeRefusedReason.MarriageUnavailable:
                return GameTexts.FindText("str_coop_player_trade_refused_marriage_unavailable");
            case PlayerPartyTradeRefusedReason.BloodFeudLeaderChanged:
                return GameTexts.FindText("str_coop_player_trade_refused_blood_feud_leader_changed");
            case PlayerPartyTradeRefusedReason.BloodFeudEnded:
                return GameTexts.FindText("str_coop_player_trade_refused_blood_feud_ended");
            case PlayerPartyTradeRefusedReason.Error:
                return GameTexts.FindText("str_coop_player_trade_refused_error");
            default:
                return null;
        }
    }

    // The message an ended interaction shows, or null for outcomes that show none.
    internal static TextObject GetOutcomeMessage(PlayerPartyInteractionOutcomeType outcomeType)
    {
        switch (outcomeType)
        {
            case PlayerPartyInteractionOutcomeType.TradeAccepted:
                return new TextObject("{=str_coop_interaction_barter_accepted}Barter offer accepted.");
            case PlayerPartyInteractionOutcomeType.TradeDeclined:
                return new TextObject("{=str_coop_interaction_trade_declined}Trade proposal declined.");
            case PlayerPartyInteractionOutcomeType.ProposalWithdrawn:
                return GameTexts.FindText("str_coop_player_interaction_withdrawn");
            case PlayerPartyInteractionOutcomeType.ClanJoinAccepted:
                return new TextObject("{=str_coop_interaction_clan_service_accepted}Clan service proposal accepted.");
            case PlayerPartyInteractionOutcomeType.ClanJoinDeclined:
                return new TextObject("{=str_coop_interaction_clan_service_declined}Clan service proposal declined.");
            case PlayerPartyInteractionOutcomeType.MarriageAccepted:
                return GameTexts.FindText("str_coop_marriage_accepted");
            case PlayerPartyInteractionOutcomeType.MarriageDeclined:
                return GameTexts.FindText("str_coop_marriage_declined");
            case PlayerPartyInteractionOutcomeType.VassalAccepted:
                return new TextObject("{=str_coop_interaction_vassalage_accepted}Vassalage offer accepted.");
            case PlayerPartyInteractionOutcomeType.VassalDeclined:
                return new TextObject("{=str_coop_interaction_vassalage_declined}Vassalage offer declined.");
            case PlayerPartyInteractionOutcomeType.MercenaryAccepted:
                return new TextObject("{=str_coop_interaction_mercenary_accepted}Mercenary offer accepted.");
            case PlayerPartyInteractionOutcomeType.MercenaryDeclined:
                return new TextObject("{=str_coop_interaction_mercenary_declined}Mercenary offer declined.");
            case PlayerPartyInteractionOutcomeType.MapTrackingAccepted:
                return GameTexts.FindText("str_coop_map_tracking_accepted");
            case PlayerPartyInteractionOutcomeType.MapTrackingDeclined:
                return GameTexts.FindText("str_coop_map_tracking_declined");
            case PlayerPartyInteractionOutcomeType.MapTrackingStopped:
                return GameTexts.FindText("str_coop_map_tracking_stopped");
            case PlayerPartyInteractionOutcomeType.PracticeBattleAccepted:
                return GameTexts.FindText("str_coop_practice_battle_accepted");
            case PlayerPartyInteractionOutcomeType.PracticeBattleDeclined:
                return GameTexts.FindText("str_coop_practice_battle_declined");
            case PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable:
                return GameTexts.FindText("str_coop_practice_battle_start_failed");
            default:
                return null;
        }
    }

    private PlayerPartyInteractionSession FindExistingSession(string partyId)
    {
        if (!sessionsByPartyId.TryGetValue(partyId, out var sessionId))
            return null;

        if (sessionsById.TryGetValue(sessionId, out var session))
            return session;

        sessionsByPartyId.TryRemove(partyId, out _);
        return null;
    }

    private static bool IsSamePair(PlayerPartyInteractionSession session, string partyA, string partyB)
        => (session.InitiatorPartyId == partyA && session.ResponderPartyId == partyB) ||
           (session.InitiatorPartyId == partyB && session.ResponderPartyId == partyA);

    private static bool AreHostile(PartyBase initiatorParty, PartyBase responderParty)
    {
        var initiatorFaction = initiatorParty?.MapFaction;
        var responderFaction = responderParty?.MapFaction;

        if (initiatorFaction == null || responderFaction == null) return false;
        if (initiatorFaction == responderFaction) return false;

        return FactionManager.IsAtWarAgainstFaction(initiatorFaction, responderFaction) ||
               HasFactionWar(initiatorFaction, responderFaction) ||
               HasFactionWar(responderFaction, initiatorFaction);
    }

    private static bool HasFactionWar(IFaction faction, IFaction otherFaction)
    {
        try
        {
            return faction.FactionsAtWarWith?.Contains(otherFaction) == true;
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    private static void HoldParty(MobileParty party)
    {
        if (party == null) return;

        party.SetMoveModeHold();
        MessageBroker.Instance.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }

    private static string GetPartyName(PartyBase party, string fallback)
        => party?.LeaderHero?.Name?.ToString() ?? party?.Name?.ToString() ?? fallback;

    private static bool TryGetSessionPartyId(PlayerPartyInteractionSession session, NetPeer peer, out string partyId)
    {
        partyId = null;

        if (ReferenceEquals(peer, session.InitiatorPeer))
        {
            partyId = session.InitiatorPartyId;
            return true;
        }

        if (session.ResponderPeer != null && ReferenceEquals(peer, session.ResponderPeer))
        {
            partyId = session.ResponderPartyId;
            return true;
        }

        return false;
    }

    private void TryOpenHostileEncounter(NetworkPlayerPartyHostileEncounterStarted message)
    {
        if (!TryResolveHostileEncounter(message, out var attacker, out var defender, out var mapEvent))
            return;

        var localSide = GetLocalHostileEncounterSide(attacker, defender);
        if (localSide == BattleSideEnum.None)
            return;

        if (IsHostileEncounterClosed(message))
        {
            CloseLocalPlayerPartyEncounter(localSide == BattleSideEnum.Attacker ? attacker.MobileParty : defender.MobileParty);
            closedHostileEncounterMapEventIds.Remove(message.AttackerPartyId);
            closedHostileEncounterMapEventIds.Remove(message.DefenderPartyId);
            return;
        }

        if (IsCurrentLocalInteractionSession(message.SessionId))
            hostileEncounterSessionIds.Add(message.SessionId);

        OpenHostileEncounter(attacker, defender, mapEvent, localSide);
    }

    private bool IsHostileEncounterClosed(NetworkPlayerPartyHostileEncounterStarted message)
        => IsPartyEncounterClosed(message.AttackerPartyId, message.MapEventId) ||
           IsPartyEncounterClosed(message.DefenderPartyId, message.MapEventId);

    // A battle's close names its map event, so it must not close that party's hostile encounter in a later battle.
    private bool IsPartyEncounterClosed(string partyId, string mapEventId)
        => partyId != null &&
           closedHostileEncounterMapEventIds.TryGetValue(partyId, out var closedMapEventId) &&
           ClosesHostileEncounter(closedMapEventId, mapEventId);

    internal static bool ClosesHostileEncounter(string closedMapEventId, string startedMapEventId)
        => closedMapEventId == null || closedMapEventId == startedMapEventId;

    private bool TryResolveHostileEncounter(
        NetworkPlayerPartyHostileEncounterStarted message,
        out PartyBase attacker,
        out PartyBase defender,
        out MapEvent mapEvent)
    {
        attacker = null;
        defender = null;
        mapEvent = null;

        var resolvedAttacker = default(PartyBase);
        var resolvedDefender = default(PartyBase);
        var resolvedMapEvent = default(MapEvent);
        var deadline = DateTime.UtcNow + configuration.ObjectCreationTimeout;
        bool IsReady() =>
            objectManager.TryGetObject(message.AttackerPartyId, out resolvedAttacker) &&
            objectManager.TryGetObject(message.DefenderPartyId, out resolvedDefender) &&
            objectManager.TryGetObject(message.MapEventId, out resolvedMapEvent) &&
            IsHostileEncounterReady(resolvedMapEvent, resolvedAttacker, resolvedDefender);

        if (GameThread.WaitWhilePumping(IsReady, deadline))
        {
            attacker = resolvedAttacker;
            defender = resolvedDefender;
            mapEvent = resolvedMapEvent;
            return true;
        }
        Logger.Error(
            "Timed out waiting for player-party hostile encounter map event. SessionId={SessionId}, MapEventId={MapEventId}, AttackerPartyId={AttackerPartyId}, DefenderPartyId={DefenderPartyId}",
            message.SessionId,
            message.MapEventId,
            message.AttackerPartyId,
            message.DefenderPartyId);
        return false;
    }

    private static bool IsHostileEncounterReady(MapEvent mapEvent, PartyBase attacker, PartyBase defender)
    {
        if (mapEvent == null || attacker == null || defender == null)
            return false;

        if (attacker.MapEventSide == null || defender.MapEventSide == null)
            return false;

        return HasMapEventParty(attacker.MapEventSide, attacker) &&
               HasMapEventParty(defender.MapEventSide, defender) &&
               (mapEvent.AttackerSide == attacker.MapEventSide || mapEvent.DefenderSide == attacker.MapEventSide) &&
               (mapEvent.AttackerSide == defender.MapEventSide || mapEvent.DefenderSide == defender.MapEventSide);
    }

    private static bool HasMapEventParty(MapEventSide side, PartyBase party)
        => side?.Parties?.Any(p => p.Party == party) == true;

    private static void OpenHostileEncounter(PartyBase attacker, PartyBase defender, MapEvent mapEvent, BattleSideEnum localSide)
    {
        if (PlayerEncounter.Current != null && PlayerEncounter.Battle != mapEvent)
            PlayerEncounter.Finish(true);

        using (new AllowedThread())
        {
            var tracker = mapEvent.TroopUpgradeTracker;
            EncounterManager.RestartPlayerEncounter(attacker, defender);
            RestoreTroopUpgradeTracker(mapEvent, tracker);
        }

        AssignLocalHostileEncounter(attacker, defender, mapEvent, localSide);
    }

    /// <summary>
    /// [Client, under AllowedThread] Restarting finishes a joined encounter, and vanilla LeaveBattle then drops the main
    /// party's tracker that the server keeps, so a later hero hit would find none. The party is re-attached right after.
    /// </summary>
    internal static void RestoreTroopUpgradeTracker(MapEvent mapEvent, TroopUpgradeTracker tracker)
    {
        if (tracker == null || mapEvent.IsFinalized || mapEvent.TroopUpgradeTracker != null) return;

        mapEvent.TroopUpgradeTracker = tracker;
    }

    private static BattleSideEnum GetLocalHostileEncounterSide(PartyBase attacker, PartyBase defender)
    {
        if (attacker.MobileParty?.IsControlledByThisInstance() == true)
            return BattleSideEnum.Attacker;

        if (defender.MobileParty?.IsControlledByThisInstance() == true)
            return BattleSideEnum.Defender;

        return BattleSideEnum.None;
    }

    private static void AssignLocalHostileEncounter(PartyBase attacker, PartyBase defender, MapEvent mapEvent, BattleSideEnum localSide)
    {
        var encounter = PlayerEncounter.Current;
        if (encounter == null) return;
        if (localSide != BattleSideEnum.Attacker && localSide != BattleSideEnum.Defender) return;

        var localParty = localSide == BattleSideEnum.Attacker ? attacker : defender;
        localParty._mapEventSide = mapEvent.GetMapEventSide(localSide);
        encounter._attackerParty = attacker;
        encounter._defenderParty = defender;
        encounter._encounteredParty = localSide == BattleSideEnum.Attacker ? defender : attacker;
        encounter._mapEvent = mapEvent;
        encounter.PlayerSide = localSide;
        encounter.OpponentSide = localSide == BattleSideEnum.Attacker ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
        encounter.IsJoinedBattle = true;

        GameMenu.SwitchToMenu("encounter");
    }

    private bool TryGetControlledSessionParty(
        NetworkPlayerPartyInteractionStarted message,
        out string myPartyId,
        out string otherPartyId)
    {
        myPartyId = null;
        otherPartyId = null;

        if (objectManager.TryGetObject<PartyBase>(message.InitiatorPartyId, out var initiatorParty) &&
            initiatorParty.MobileParty?.IsControlledByThisInstance() == true)
        {
            myPartyId = message.InitiatorPartyId;
            otherPartyId = message.ResponderPartyId;
            return true;
        }

        if (objectManager.TryGetObject<PartyBase>(message.ResponderPartyId, out var responderParty) &&
            responderParty.MobileParty?.IsControlledByThisInstance() == true)
        {
            myPartyId = message.ResponderPartyId;
            otherPartyId = message.InitiatorPartyId;
            return true;
        }

        return false;
    }

    private bool TryGetLocalInteractionParty(NetworkPlayerPartyInteractionEnded message, out PartyBase localParty)
    {
        localParty = null;

        if (objectManager.TryGetObject<PartyBase>(message.InitiatorPartyId, out var initiatorParty) &&
            initiatorParty.MobileParty?.IsControlledByThisInstance() == true)
        {
            localParty = initiatorParty;
            return true;
        }

        if (objectManager.TryGetObject<PartyBase>(message.ResponderPartyId, out var responderParty) &&
            responderParty.MobileParty?.IsControlledByThisInstance() == true)
        {
            localParty = responderParty;
            return true;
        }

        return false;
    }

    private bool IsCurrentLocalInteractionSession(string sessionId)
        => PlayerPartyInteractionDialogState.SessionId == sessionId ||
           trade.SessionId == sessionId;

    private void EnsurePresentationTickListener()
    {
        if (presentationTickRegistered || Campaign.Current == null) return;

        CampaignEvents.TickEvent.AddNonSerializedListener(this, _ => TryOpenPendingMapConversation());
        presentationTickRegistered = true;
    }

    private void TryOpenPendingMapConversation()
    {
        if (!PlayerPartyInteractionDialogState.HasActiveState) return;

        var sessionId = PlayerPartyInteractionDialogState.SessionId;
        if (endedInteractionSessionIds.Contains(sessionId)) return;

        TryOpenMapConversation(sessionId, PlayerPartyInteractionDialogState.PartyId, PlayerPartyInteractionDialogState.OtherPartyId);
    }

    /// <summary>
    /// An attached army member is permanently at army_wait; without this the interaction dialog
    /// (and therefore the barter screen) could never open for them, since CanOpenMapConversation
    /// otherwise bails on any open menu.
    /// </summary>
    internal static bool IsBenignConversationMenu(string menuId)
    {
        return menuId != null && BenignConversationMenuIds.Contains(menuId);
    }

    // Pure decision, split out from the ambient-state collector below so it can be unit-tested without a campaign.
    internal static bool CanOpenMapConversation(
        bool atMenu, string currentMenuId, bool topScreenIsMapScreen, bool hasUnrelatedLiveEncounter)
    {
        if (hasUnrelatedLiveEncounter)
        {
            return false;
        }

        if (atMenu && !IsBenignConversationMenu(currentMenuId))
        {
            return false;
        }

        return topScreenIsMapScreen;
    }

    // Convenience overload for callers/tests with no live encounter in play.
    internal static bool CanOpenMapConversation(bool atMenu, string currentMenuId, bool topScreenIsMapScreen)
    {
        return CanOpenMapConversation(atMenu, currentMenuId, topScreenIsMapScreen, hasUnrelatedLiveEncounter: false);
    }

    private static bool CanOpenMapConversation(PartyBase sessionOtherParty)
    {
        if (!(GameStateManager.Current?.ActiveState is MapState mapState))
        {
            return false;
        }

        var mapScreen = MapScreen.Instance;
        return CanOpenMapConversation(
            mapState.AtMenu,
            Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId,
            mapScreen != null && ScreenManager.TopScreen == mapScreen,
            HasUnrelatedLiveEncounter(sessionOtherParty, PlayerPartyInteractionDialogState.IsInitiator));
    }

    // True when the local player is idle in a PlayerEncounter whose other side is not the party this
    // interaction session is against.
    internal static bool HasUnrelatedLiveEncounter(PartyBase sessionOtherParty, bool localPlayerInitiated)
    {
        if (PlayerEncounter.Current == null)
        {
            return false;
        }
        
        if (localPlayerInitiated && PlayerPartyInteractionDialogState.InitiatingEncounterStillCurrent())
        {
            return false;
        }

        return !ReferenceEquals(PlayerEncounter.EncounteredParty, sessionOtherParty);
    }

    private static void CloseLocalPlayerPartyEncounter(MobileParty localParty)
    {
        var hadPlayerEncounter = PlayerEncounter.Current != null;

        if (hadPlayerEncounter)
        {
            PlayerEncounter.LeaveEncounter = true;
            try
            {
                PlayerEncounter.Finish(true);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
            }
        }

        // A party that was only parked in a benign army wait menu (no encounter of its own) stays in that
        // menu: Campaign.Tick re-activates it regardless, and exiting here just causes a one-frame flicker.
        if (!hadPlayerEncounter &&
            IsBenignConversationMenu(Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId))
        {
            ClearLocalPartyEngageOrder(localParty);
            return;
        }

        if (Campaign.Current?.CurrentMenuContext != null)
        {
            GameMenu.ExitToLast();
        }

        ClearLocalPartyEngageOrder(localParty);
    }

    private static void ClearLocalPartyEngageOrder(MobileParty party)
    {
        if (party?.Ai == null) return;
        if (party.MapEvent != null) return;

        party.SetMoveModeHold();
        MessageBroker.Instance.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }

    private void TryOpenMapConversation(string sessionId, string myPartyId, string otherPartyId)
    {
        if (openedConversationSessionIds.Contains(sessionId)) return;
        if (endedInteractionSessionIds.Contains(sessionId)) return;

        if (!objectManager.TryGetObject<PartyBase>(myPartyId, out var myParty)) return;
        if (!objectManager.TryGetObject<PartyBase>(otherPartyId, out var otherParty)) return;

        if (!CanOpenMapConversation(otherParty)) return;

        var myCharacter = myParty.LeaderHero?.CharacterObject;
        var otherCharacter = otherParty.LeaderHero?.CharacterObject;
        if (myCharacter == null || otherCharacter == null) return;

        var conversationManager = Campaign.Current?.ConversationManager;
        if (conversationManager == null) return;
        if (conversationManager.IsConversationInProgress) return;

        var playerData = new ConversationCharacterData(myCharacter, myParty, false, false, false, false, false, false);
        var otherData = new ConversationCharacterData(otherCharacter, otherParty, false, false, false, false, false, false);

        try
        {
            if (myParty.MobileParty?.IsCurrentlyAtSea == true)
                CampaignMission.OpenConversationMission(playerData, otherData);
            else
                conversationManager.OpenMapConversation(playerData, otherData);

            PlayerPartyInteractionDialogState.RefreshConversation();
            openedConversationSessionIds.Add(sessionId);
        }
        catch (NullReferenceException ex)
        {
            Logger.Warning(ex, "Unable to open player party map conversation view");
        }
    }

    private void OpenTrade(NetworkPlayerPartyInteractionState state)
    {
        if (trade.IsActive) return;
        if (!objectManager.TryGetObject<PartyBase>(state.PartyId, out var myParty)) return;
        if (!objectManager.TryGetObject<PartyBase>(state.OtherPartyId, out var otherParty)) return;

        trade.Begin(state.SessionId, myParty, state.PartyId, state.OtherPlayerName);

        // Item rosters are server authoritative and already replicated, so the screen builds from the local copies.
        try
        {
            OpenBarter(myParty, otherParty);
        }
        catch (NullReferenceException ex)
        {
            Logger.Warning(ex, "Unable to open player party barter screen");
        }
    }

    private static void OpenBarter(PartyBase myParty, PartyBase otherParty)
    {
        var myHero = myParty?.LeaderHero;
        var otherHero = otherParty?.LeaderHero;
        if (myHero == null || otherHero == null) return;

        var barterData = new BarterData(myHero, otherHero, myParty, otherParty, null, 0, false);
        AddBarterGroups(barterData);
        AddPartyBarterables(barterData, myHero, otherHero, myParty, otherParty);
        AddPartyBarterables(barterData, otherHero, myHero, otherParty, myParty);

        BarterManager.Instance.BeginPlayerBarter(barterData);
    }

    internal static void AddBarterGroups(BarterData barterData)
    {
        barterData.AddBarterGroup(new FiefBarterGroup());
        barterData.AddBarterGroup(new PlayerPartyTroopBarterGroup());
        barterData.AddBarterGroup(new PrisonerBarterGroup());
        barterData.AddBarterGroup(new ItemBarterGroup());
        barterData.AddBarterGroup(new OtherBarterGroup());
        barterData.AddBarterGroup(new PlayerPartyMarriageBarterGroup());
        barterData.AddBarterGroup(new PlayerPartyShipBarterGroup());
        barterData.AddBarterGroup(new GoldBarterGroup());
    }

    internal static void AddPartyBarterables(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (ownerHero.Gold > 0)
        {
            barterData.AddBarterable<GoldBarterGroup>(
                new GoldBarterable(ownerHero, otherHero, ownerParty, otherParty, ownerHero.Gold),
                false);
        }

        AddPartyPeaceBarterable(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyBloodFeudBarterable(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyFiefBarterables(barterData, ownerHero, otherHero);
        AddPartyPrisonerBarterables(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyItemBarterables(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyTroopBarterables(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyShipBarterables(barterData, ownerHero, otherHero, ownerParty, otherParty);
        AddPartyMarriageBarterables(barterData, ownerHero, ownerParty, otherParty);
    }

    private static void AddPartyPeaceBarterable(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (!PlayerPartyPeaceBarterable.CanOfferPeace(ownerParty, otherParty)) return;

        barterData.AddBarterable<OtherBarterGroup>(
            new PlayerPartyPeaceBarterable(ownerHero, otherHero, ownerParty, otherParty),
            false);
    }

    private static void AddPartyBloodFeudBarterable(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (!PlayerPartyBloodFeudBarterable.CanOffer(ownerParty, otherParty)) return;

        barterData.AddBarterable<OtherBarterGroup>(
            new PlayerPartyBloodFeudBarterable(ownerHero, otherHero, ownerParty, otherParty),
            false);
    }

    private static void AddPartyFiefBarterables(BarterData barterData, Hero ownerHero, Hero otherHero)
    {
        if (ownerHero?.Clan == null || otherHero == null) return;

        foreach (var fief in GetAllFiefs())
        {
            if (fief?.OwnerClan?.Leader != ownerHero) continue;
            if (fief.Settlement == null) continue;

            barterData.AddBarterable<FiefBarterGroup>(
                new FiefBarterable(fief.Settlement, ownerHero, otherHero),
                false);
        }
    }

    private static IEnumerable<Town> GetAllFiefs()
    {
        try
        {
            return Town.AllFiefs ?? Enumerable.Empty<Town>();
        }
        catch (NullReferenceException)
        {
            return Enumerable.Empty<Town>();
        }
    }

    private static void AddPartyPrisonerBarterables(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (ownerParty == null) return;

        foreach (var prisoner in GetPrisonerHeroes(ownerParty))
        {
            if (prisoner?.HeroObject == null) continue;

            barterData.AddBarterable<PrisonerBarterGroup>(
                new TransferPrisonerBarterable(prisoner.HeroObject, ownerHero, ownerParty, otherHero, otherParty),
                false);
        }

        if (ownerParty.PrisonRoster == null) return;

        foreach (var prisoners in ownerParty.PrisonRoster.GetTroopRoster())
        {
            if (prisoners.Number <= 0 || prisoners.Character == null || prisoners.Character.IsHero) continue;

            barterData.AddBarterable<PrisonerBarterGroup>(
                new PlayerPartyPrisonerBarterable(ownerHero, otherHero, ownerParty, otherParty, prisoners),
                false);
        }
    }

    private static IEnumerable<CharacterObject> GetPrisonerHeroes(PartyBase party)
    {
        try
        {
            return party.PrisonerHeroes ?? Enumerable.Empty<CharacterObject>();
        }
        catch (NullReferenceException)
        {
            return Enumerable.Empty<CharacterObject>();
        }
    }

    private static void AddPartyItemBarterables(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (ownerParty?.ItemRoster == null) return;

        foreach (var item in ownerParty.ItemRoster)
        {
            if (item.Amount <= 0 || item.EquipmentElement.Item == null) continue;

            barterData.AddBarterable<ItemBarterGroup>(new ItemBarterable(
                ownerHero,
                otherHero,
                ownerParty,
                otherParty,
                item,
                Math.Max(0, item.EquipmentElement.Item.Value)), false);
        }
    }

    private static void AddPartyTroopBarterables(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        if (ownerParty?.MemberRoster == null) return;

        foreach (var troop in ownerParty.MemberRoster.GetTroopRoster())
        {
            if (troop.Number <= 0 || troop.Character == null) continue;
            if (troop.Character == ownerHero?.CharacterObject) continue;

            barterData.AddBarterable<PlayerPartyTroopBarterGroup>(
                new PlayerPartyTroopBarterable(ownerHero, otherHero, ownerParty, otherParty, troop),
                false);
        }
    }

    private static void AddPartyShipBarterables(
        BarterData barterData,
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        foreach (var ship in ownerParty.Ships)
        {
            if (!PlayerPartyShipBarterable.CanOfferShip(ship)) continue;

            barterData.AddBarterable<PlayerPartyShipBarterGroup>(
                new PlayerPartyShipBarterable(ownerHero, otherHero, ownerParty, otherParty, ship),
                false);
        }
    }

    private static void AddPartyMarriageBarterables(
        BarterData barterData,
        Hero ownerHero,
        PartyBase ownerParty,
        PartyBase otherParty)
    {
        foreach (var (hero, spouse) in PlayerPartyMarriageBarterable.GetMarriageCandidates(ownerParty, otherParty))
        {
            barterData.AddBarterable<PlayerPartyMarriageBarterGroup>(
                new PlayerPartyMarriageBarterable(ownerHero, ownerParty, hero, spouse),
                false);
        }
    }
}
