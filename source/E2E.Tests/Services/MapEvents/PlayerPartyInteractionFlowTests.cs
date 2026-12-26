using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using Coop.Core.Client.Services.MobileParties.Messages;
using Coop.Core.Client.Services.SiegeEvents.Handlers;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.Stances.Messages;
using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.Bandits.Messages;
using GameInterface.Services.Barters;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Interfaces;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MapTracking;
using GameInterface.Services.MapTracking.Messages;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyComponents.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Stances.Messages;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using Helpers;
using LiteNetLib;
using Missions.Messages;
using Moq;
using System.Reflection;
using System.Xml;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CampaignBehaviors.BarterBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Core;
using TaleWorlds.Core.ImageIdentifiers;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using GameInterface.Services.Clans.Data;
using TaleWorlds.ObjectSystem;

namespace E2E.Tests.Services.MapEvents;

public partial class PlayerPartyInteractionFlowTests : MapEventTestBase
{
    // The troop count of every stack on a barter screen built by RunOnInitiatorBarterScreen.
    private const int TroopStackSize = 5;

    private static Action? beforePvpNotificationDrain;
    private static List<(PartyBase Attacker, PartyBase Defender)>? recordedPartyEncounters;

    private readonly ModOptions optionsBeforeTest = ModConfigProvider.ModOptions;

    public PlayerPartyInteractionFlowTests(ITestOutputHelper output) : base(output)
    {
        ClearPlayerPartyInteractionState();
        // Practice battles are off until the host turns them on.
        ModConfigProvider.ModOptions = new ModOptions(ModConfigProvider.ModOptions, practiceBattlesEnabled: true);
    }

    public override void Dispose()
    {
        ModConfigProvider.ModOptions = optionsBeforeTest;
        base.Dispose();
    }

    [Fact]
    public void ClientRequest_PlayerPartyInteraction_StartsServerDrivenDialogStates()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single();
        Assert.Equal(initiatorPartyId, started.InitiatorPartyId);
        Assert.Equal(responderPartyId, started.ResponderPartyId);

        var states = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(states, s =>
            s.SessionId == started.SessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions &&
            s.IsInitiator &&
            s.Options.Contains(PlayerPartyInteractionOption.TradeProposal));
        Assert.Contains(states, s =>
            s.SessionId == started.SessionId &&
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForProposal &&
            !s.IsInitiator &&
            s.Options.SequenceEqual(new[] { PlayerPartyInteractionOption.Leave }));
    }

    [Fact]
    public void ClientRequest_InactivePlayerParty_DeniesWithoutStartingDialog()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            responderParty.MobileParty.IsActive = false;
        });
        Server.NetworkSentMessages.Clear();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>().Single();
        Assert.Equal(ConversationDeniedReason.PlayerUnavailable, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void ClientRequest_BesiegingPlayer_DeniesWithoutStartingDialog()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            responderParty.MobileParty._besiegerCamp = ObjectHelper.SkipConstructor<BesiegerCamp>();
        });
        Server.NetworkSentMessages.Clear();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>().Single();
        Assert.Equal(ConversationDeniedReason.PlayerUnavailable, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void ClientRequest_PlayerDefendingBesiegedSettlement_DeniesWithoutStartingDialog()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            settlement.SiegeEvent = ObjectHelper.SkipConstructor<SiegeEvent>();
            initiatorParty.MobileParty._currentSettlement = settlement;
        });
        Server.NetworkSentMessages.Clear();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>().Single();
        Assert.Equal(ConversationDeniedReason.PlayerUnavailable, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void OppositeDirectionInteractionRequest_ForReservedPair_IsIdempotent()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        RequestInteraction(client2, responderPartyId, initiatorPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionDenied>());
    }

    [Fact]
    public async System.Threading.Tasks.Task PvpInteractionNotifications_ConcurrentEnd_PreservesStartThenEndOrder()
    {
        var (client, _, attackerPartyId, defenderPartyId) = CreateTwoPlayerParties();
        var handler = Server.Resolve<ConversationRequestHandler>();
        PartyBase? attacker = null;
        Server.Call(() =>
            Assert.True(Server.ObjectManager.TryGetObject(attackerPartyId, out attacker)));
        Assert.NotNull(attacker);

        var notifyStarted = AccessTools.Method(
            typeof(ConversationRequestHandler),
            "NotifyPvpInteractionStarted");
        var endInteraction = AccessTools.Method(
            typeof(ConversationRequestHandler),
            "EndPvpInteraction");
        var drainNotifications = AccessTools.Method(
            typeof(ConversationRequestHandler),
            "DrainPvpInteractionNotifications");
        var networkRouting = GetNetworkRoutingMethod();
        Assert.NotNull(notifyStarted);
        Assert.NotNull(endInteraction);
        Assert.NotNull(drainNotifications);

        using var drainEntered = new System.Threading.ManualResetEventSlim();
        using var releaseDrain = new System.Threading.ManualResetEventSlim();
        beforePvpNotificationDrain = () =>
        {
            drainEntered.Set();
            Assert.True(releaseDrain.Wait(TimeSpan.FromSeconds(5)));
        };

        var harmony = new Harmony($"{nameof(PlayerPartyInteractionFlowTests)}.pvp-notification-order");
        harmony.Patch(
            drainNotifications,
            prefix: new HarmonyMethod(
                typeof(PlayerPartyInteractionFlowTests),
                nameof(BlockPvpNotificationDrain)));
        harmony.Patch(
            networkRouting,
            prefix: new HarmonyMethod(
                typeof(PlayerPartyInteractionFlowTests),
                nameof(SuppressNetworkRouting)));

        Server.NetworkSentMessages.Clear();
        var request = new NetworkRequestConversation(
            defenderPartyId,
            attackerPartyId,
            forcePlayerOutFromSettlement: false,
            source: ConversationRestartSource.PlayerEncounter,
            armyTalkEncounter: false,
            requestId: "ordered-pvp-notification");

        try
        {
            var startTask = System.Threading.Tasks.Task.Run(() => Server.Call(() =>
                notifyStarted.Invoke(handler, new object[] { client.NetPeer, request, attacker! })));
            Assert.True(drainEntered.Wait(TimeSpan.FromSeconds(5)));

            await System.Threading.Tasks.Task.Run(() =>
                endInteraction.Invoke(
                    handler,
                    new object?[] { client.NetPeer, request.RequestId, true }));

            releaseDrain.Set();
            await startTask;
        }
        finally
        {
            releaseDrain.Set();
            beforePvpNotificationDrain = null;
            harmony.Unpatch(drainNotifications, HarmonyPatchType.Prefix, harmony.Id);
            harmony.Unpatch(networkRouting, HarmonyPatchType.Prefix, harmony.Id);
        }

        var notifications = Server.NetworkSentMessages.Messages
            .Where(message =>
                message is NetworkPlayerInteractionStarted ||
                message is NetworkPlayerInteractionEnded)
            .ToArray();
        Assert.Collection(
            notifications,
            message => Assert.Equal(
                defenderPartyId,
                Assert.IsType<NetworkPlayerInteractionStarted>(message).DefenderPartyId),
            message => Assert.Equal(
                defenderPartyId,
                Assert.IsType<NetworkPlayerInteractionEnded>(message).DefenderPartyId));
    }

    [Fact]
    public void TradeProposal_AcceptedByResponder_EntersTradeActiveForBothParties()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initiatorInitialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        SubmitDialogOption(client1, initiatorInitialState, PlayerPartyInteractionOption.TradeProposal);

        var submittedOption = client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>().Single();
        Assert.Equal(sessionId, submittedOption.SessionId);
        Assert.Equal(initiatorPartyId, submittedOption.PartyId);
        Assert.Equal(PlayerPartyInteractionOption.TradeProposal, submittedOption.Option);

        var proposalStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(proposalStates, s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForResponse &&
            s.Proposal == PlayerPartyInteractionProposal.Trade);
        var responderState = Assert.Single(proposalStates, s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.Trade &&
            s.Options.Contains(PlayerPartyInteractionOption.AcceptProposal));
        client2.SimulateMessage(Server.NetPeer, responderState);
        client2.Call(() =>
        {
            Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
            Assert.Equal(responderPartyId, PlayerPartyInteractionDialogState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.ProposalPending, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal(PlayerPartyInteractionProposal.Trade, PlayerPartyInteractionDialogState.Proposal);
            Assert.Equal("I have a proposal that may benefit us both.", PlayerPartyInteractionDialogState.GetDialogText());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.AcceptProposal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.DeclineProposal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
        });

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var tradeStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(tradeStates, s => s.PartyId == initiatorPartyId && s.Phase == PlayerPartyInteractionPhase.TradeActive);
        Assert.Contains(tradeStates, s => s.PartyId == responderPartyId && s.Phase == PlayerPartyInteractionPhase.TradeActive);
    }

    [Fact]
    public void MapTrackingRequest_AcceptedByResponder_TracksBothPlayers()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        Assert.Contains(PlayerPartyInteractionOption.RequestMapTracking, GetInitiatorOptions(sessionId, initiatorPartyId));

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.RequestMapTracking);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        Assert.Equal(
            PlayerPartyInteractionOutcomeType.MapTrackingAccepted,
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        Assert.True(Server.NetworkSentMessages.GetMessages<NetworkPlayerMapTrackingChanged>().Single().IsTracking);
        Assert.Contains("PlayerTwo", GetServerPlayer("PlayerOne").MapTrackedControllerIds);
        Assert.Contains("PlayerOne", GetServerPlayer("PlayerTwo").MapTrackedControllerIds);
    }

    [Fact]
    public void StopMapTracking_ByInitiator_EndsTrackingForBothPlayers()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        Server.Call(() => Server.Resolve<IPlayerMapTracking>().Apply("PlayerOne", "PlayerTwo", true));
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var options = GetInitiatorOptions(sessionId, initiatorPartyId);
        Assert.Contains(PlayerPartyInteractionOption.StopMapTracking, options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.RequestMapTracking, options);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.StopMapTracking);

        Assert.Equal(
            PlayerPartyInteractionOutcomeType.MapTrackingStopped,
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        Assert.Empty(GetServerPlayer("PlayerOne").MapTrackedControllerIds);
        Assert.Empty(GetServerPlayer("PlayerTwo").MapTrackedControllerIds);
    }

    private PlayerPartyInteractionOption[] GetInitiatorOptions(string sessionId, string initiatorPartyId) =>
        Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions).Options;

    private GameInterface.Services.Players.Data.Player GetServerPlayer(string controllerId)
    {
        Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(controllerId, out var player));
        return player;
    }

    [Fact]
    public void OfferServices_WithNoEnabledServiceOptions_ShowsDisabledOptionsAndCanEndInteraction()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var responderClanLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderClanLeaderId, out var responderClanLeader));

            responderClanLeader.Clan = responderParty.LeaderHero.Clan;
            responderParty.LeaderHero.Clan.SetLeader(responderClanLeader);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.JoinClan, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.Mercenary, initialState.EnabledOptions);
        Assert.Equal(PlayerPartyInteractionVassalUnavailableReason.TargetIsNotKingdomLeader, initialState.VassalUnavailableReason);
        Assert.Equal(ClanJoinUnavailableReason.TargetIsNotClanLeader, initialState.ClanJoinUnavailableReason);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow, initialState.MercenaryUnavailableReason);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        OpenServiceOptions(client1, initialState);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });

        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Leave);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.Left, ended.OutcomeType);
    }

    [Fact]
    public void OfferServices_WithClanLeader_ShowsJoinClanEnabledAndNevermind()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        OpenServiceOptions(client1, initialState);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
        });
    }

    [Fact]
    public void OfferServices_WithTierOneClanAndKingdomLeader_DisablesVassal()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 1);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionVassalUnavailableReason.InitiatorClanTierTooLow, initialState.VassalUnavailableReason);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var explanation));
            Assert.Equal("Your clan must be at least tier 2 to swear allegiance.", explanation.ToString());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void OfferServices_WithTierZeroClan_DisablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 0);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow, initialState.MercenaryUnavailableReason);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var explanation));
            Assert.Equal("Your clan must be at least tier 2 to swear allegiance.", explanation.ToString());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var explanation1));
            Assert.Equal("Your clan must be at least tier 1 to join as mercenary.", explanation1.ToString());
        });
    }

    [Fact]
    public void OfferServices_WithStrongWar_DisablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);

            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 1000);
            Assert.Equal(1000, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(0, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength > Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.IncompatibleWars, initialState.MercenaryUnavailableReason);
        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var explanation1));
            Assert.Equal("You are at war with a faction the other player's kingdom is not at war with.", explanation1.ToString());
        });
    }

    [Fact]
    public void OfferServices_WithWeakWar_EnablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            // Manually set the id property since this never happens KingdomCreator,
            // else the GetStance lookup fails since it orders the faction based on id.
            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);

            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 10);
            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(responderParty.LeaderHero.Clan, 500);
            Assert.Equal(10, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(500, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength < Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.None, initialState.MercenaryUnavailableReason);
        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void MercenaryServiceProposal_AcceptedByKingdomLeader_JoinsKingdomMercenaryOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.True(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    // The kingdom has one clan, its ruler's, and the limit is one. Mercenaries only meet the limit when counted.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OfferServices_KingdomAtMaxClans_DisablesVassalAndACountedMercenary(bool countMercenaries)
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { MaxClansPerKingdom = 1, MaxClansPerKingdomCountsMercenaries = countMercenaries });
        try
        {
            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
            var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
                s.SessionId == sessionId &&
                s.PartyId == initiatorPartyId &&
                s.Phase == PlayerPartyInteractionPhase.InitialOptions);
            OpenServiceOptions(client1, initialState);

            const string fullText = "That kingdom already has the most clans this server allows (1).";
            client1.Call(() =>
            {
                Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var vassalExplanation));
                Assert.Equal(fullText, vassalExplanation.ToString());
                Assert.Equal(!countMercenaries, PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var mercenaryExplanation));
                if (countMercenaries)
                    Assert.Equal(fullText, mercenaryExplanation.ToString());
            });
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    [Fact]
    public void MercenarySelected_ShowsConfirmPromptAndDoesNotNotifyResponder()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        var confirmState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.MercenaryConfirm);
        Assert.Equal(PlayerPartyInteractionProposal.Mercenary, confirmState.Proposal);
        Assert.Equal(
            new[]
            {
            PlayerPartyInteractionOption.ConfirmMercenary,
            PlayerPartyInteractionOption.CancelMercenary
            },
            confirmState.Options);

        // Responder must not learn about the proposal until the initiator actually confirms.
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Where(s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending));

        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.MercenaryConfirm, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ConfirmMercenary));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelMercenary));
            Assert.Contains("Do you accept these terms?", PlayerPartyInteractionDialogState.GetDialogText());
        });
    }

    [Fact]
    public void MercenaryProposal_ResponderCannotAnswerBeforeInitiatorConfirms()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        Server.NetworkSentMessages.Clear();
        // Responder attempts to accept and decline before the initiator has confirmed the terms.
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });

        // Session should still be alive and completable via the real flow.
        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);
        var proposalStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(proposalStates, s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.Mercenary);

        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);
    }

    [Fact]
    public void MercenaryCancel_ReturnsToOfferServicesAndClearsProposal()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.CancelMercenary);

        var canceledState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId);
        Assert.Equal(PlayerPartyInteractionPhase.OfferServices, canceledState.Phase);
        Assert.Equal(PlayerPartyInteractionProposal.None, canceledState.Proposal);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Where(s => s.PartyId == responderPartyId));

        // A stale accept sent after cancellation must not resurrect the proposal.
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
    }

    [Fact]
    public void MercenaryConfirm_SubmittedTwice_DoesNotResendResponderProposal()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmMercenary);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void MercenaryProposal_DeclinedAfterConfirm_EndsWithoutJoiningKingdom()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void AcceptProposal_WithNoPendingProposal_IsIgnored()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        Server.NetworkSentMessages.Clear();
        // No proposal has been made yet, session.Proposal is still None.
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        // Session should still be usable afterward.
        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);
        Assert.Contains(
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            s => s.PartyId == responderPartyId && s.Phase == PlayerPartyInteractionPhase.ProposalPending);
    }

    [Fact]
    public void MercenaryAwardMultiplier_MatchesAcrossProposalAndAcceptance_WhenStateUnchanged()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        int expectedMultiplier = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            var initiatorClan = initiatorParty.LeaderHero.Clan;
            var targetKingdom = responderParty.LeaderHero.Clan.Kingdom;

            expectedMultiplier = Campaign.Current.Models.MinorFactionsModel.GetMercenaryAwardFactorToJoinKingdom(
                initiatorClan, targetKingdom, false);
            if (initiatorClan.IsUnderMercenaryService)
            {
                expectedMultiplier = expectedMultiplier * 3 / 2;
            }
        });

        // Multiplier shown at proposal time (session creation) matches the model's true value.
        Assert.Equal(expectedMultiplier, initialState.MercenaryAwardMultiplier);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        var confirmState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.MercenaryConfirm);
        // Multiplier shown in the confirm dialog is the same session-carried value.
        Assert.Equal(expectedMultiplier, confirmState.MercenaryAwardMultiplier);

        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        var responderProposalState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending);
        // Multiplier shown to the responder before they decide matches too.
        Assert.Equal(expectedMultiplier, responderProposalState.MercenaryAwardMultiplier);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            var initiatorClan = initiatorParty.LeaderHero.Clan;
            Assert.Equal(expectedMultiplier, initiatorClan.MercenaryAwardMultiplier);
        });
    }

    [Fact]
    public void MercenaryProposal_InitiatorLosesEligibilityBeforeAcceptance_AcceptDoesNotApplyJoin()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        // Eligibility changes after confirmation but before the responder accepts;
        // ApplyMercenaryJoin's own re-check (initiatorClan.Tier < 1) must catch this.
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan.Tier = 0;
        });

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        // The outcome fires, but ApplyMercenaryJoin's guard should have blocked appliance
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void MercenaryProposal_InitiatorLosesEligibilityByNewWarBeforeAcceptance_AcceptDoesNotApplyJoin() ////
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        // Eligibility changes after confirmation but before the responder accepts;
        // ApplyMercenaryJoin's own re-check must catch this.
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);
            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 1000);
            Assert.Equal(1000, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(0, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength > Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        // The outcome fires, but ApplyMercenaryJoin's guard should have blocked appliance
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void VassalProposalAsMercenary_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeaderAndInitiatorParty(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.NotNull(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    [Fact]
    public void VassalProposalAsMercenaryFromDifferentKingdom_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeaderAndInitiatorPartyAsDifferentMercenaryKingdom(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.NotNull(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    [Fact]
    public void OfferServices_WithEligibleClanAndKingdomLeader_EnablesVassal()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void ClanServiceProposal_Disabled_DoesNotSubmitOrJoinResponderClan()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan._fiefsCache.Add(ObjectHelper.SkipConstructor<Town>());
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.JoinClan);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.MobileParty.ActualClan);
        });
    }

    [Fact]
    public void OfferServices_SameClan_IsHidden()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignSameClan(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.TradeProposal, initialState.EnabledOptions);
    }

    [Fact]
    public void OfferServices_CoopClanLeader_AllowsVassalServiceButDisablesJoiningClan()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var (memberId, _) = CreatePlayerHeroParty("PlayerThree");
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(memberId, out var member));
            member.Clan = initiatorParty.LeaderHero.Clan;
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);
        Assert.Equal(ClanJoinUnavailableReason.OtherPlayersInClan, initialState.ClanJoinUnavailableReason);

        client1.Call(() => WithGlobalStrings(() =>
        {
            PlayerPartyInteractionDialogState.Apply(initialState);

            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.OfferServices));
            PlayerPartyInteractionDialogState.ShowServiceOptions();
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan, out var explanation));
            Assert.Equal("You cannot join another clan while other players belong to your clan.", explanation.ToString());
        }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClanServiceProposal_BecomesIneligible_IsRejected(bool beforeProposal)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);

        if (!beforeProposal)
            SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan._fiefsCache.Add(ObjectHelper.SkipConstructor<Town>());
        });
        Server.NetworkSentMessages.Clear();

        if (beforeProposal)
            SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);
        else
            SubmitOption(client2, initialState.SessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.Rejected, ended.OutcomeType);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
        });
    }

    [Fact]
    public void ClanServiceProposal_Eligible_IsAccepted()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            responderParty.LeaderHero.Clan._banner = new Banner();
        });
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>()).SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.ClanJoinAccepted, ended.OutcomeType);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
                Assert.Same(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
                Assert.Same(responderParty.LeaderHero.Clan, initiatorParty.MobileParty.ActualClan);
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VassalServiceProposal_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances(bool coopClan)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        string? coopMemberId = null;
        if (coopClan)
        {
            (coopMemberId, _) = CreatePlayerHeroParty("PlayerThree");
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(coopMemberId, out var member));
                member.Clan = initiatorParty.LeaderHero.Clan;
            });
        }

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
                Assert.Same(initiatorParty.LeaderHero, initiatorClan.Leader);
                if (coopMemberId != null)
                {
                    Assert.True(instance.ObjectManager.TryGetObject<Hero>(coopMemberId, out var member));
                    Assert.Same(initiatorClan, member.Clan);
                }
            });
        }
    }

    [Fact]
    public void TradeBarterData_IncludesPartyItemRosterBarterables()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var initiatorItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var responderItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));

            initiatorParty.ItemRoster.AddToCounts(initiatorItem, 3);
            responderParty.ItemRoster.AddToCounts(responderItem, 4);
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 5);

            var barterData = new BarterData(
                initiatorParty.LeaderHero,
                responderParty.LeaderHero,
                initiatorParty,
                responderParty,
                null,
                0,
                false);

            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

            var barterables = barterData.GetBarterables();

            Assert.Contains(barterables, b =>
                b is ItemBarterable itemBarterable &&
                itemBarterable.OriginalParty == initiatorParty &&
                itemBarterable.Group is ItemBarterGroup &&
                itemBarterable.ItemRosterElement.Amount == 3);
            Assert.Contains(barterables, b =>
                b is ItemBarterable itemBarterable &&
                itemBarterable.OriginalParty == responderParty &&
                itemBarterable.Group is ItemBarterGroup &&
                itemBarterable.ItemRosterElement.Amount == 4);
            var troopBarterable = Assert.Single(
                barterables.OfType<PlayerPartyTroopBarterable>(),
                b => b.OriginalParty == initiatorParty && b.TroopRosterElement.Character == initiatorTroop);
            Assert.Equal(initiatorParty, troopBarterable.OriginalParty);
            Assert.IsType<PlayerPartyTroopBarterGroup>(troopBarterable.Group);
            Assert.Equal(initiatorTroop, troopBarterable.TroopRosterElement.Character);
            Assert.Equal(5, troopBarterable.TroopRosterElement.Number);
            Assert.Equal("item_barterable", troopBarterable.StringID);
            Assert.IsType<CharacterImageIdentifier>(troopBarterable.GetVisualIdentifier());
        });
    }

    [Fact]
    public void TradeBarterData_LeaderWithNoDenars_OffersNoGold()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        Server.Call(() =>
        {
            var initiatorParty = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            initiatorParty.LeaderHero.Gold = 100;
            responderParty.LeaderHero.Gold = 0;

            var barterData = new BarterData(initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

            var gold = Assert.Single(barterData.GetBarterables().OfType<GoldBarterable>());
            Assert.Equal(initiatorParty, gold.OriginalParty);
            Assert.Equal(100, gold.MaxAmount);
        });
    }

    [Fact]
    public void TradeContext_CanOffer_AllowsLocalFiefsWithNullOriginalParty()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        client1.Call(() =>
        {
            Assert.True(client1.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(client1.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(client1.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            var localFief = new FiefBarterable(settlement, initiatorParty.LeaderHero, responderParty.LeaderHero);
            var remoteFief = new FiefBarterable(settlement, responderParty.LeaderHero, initiatorParty.LeaderHero);

            Assert.Null(localFief.OriginalParty);
            Assert.Null(remoteFief.OriginalParty);

            var trade = client1.Resolve<IPlayerPartyTradeContext>();
            trade.Begin("session-1", initiatorParty, initiatorPartyId, "PlayerTwo");

            Assert.True(trade.CanOffer(localFief));
            Assert.False(trade.CanOffer(remoteFief));
        });
    }

    [Fact]
    public void TradeAccept_FromBothParties_AppliesAcceptedTradeContents()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var initiatorItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var responderItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var responderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var initiatorPrisonerId = TestEnvironment.CreateRegisteredObject<Hero>();
        var responderPrisonerId = TestEnvironment.CreateRegisteredObject<Hero>();
        var initiatorSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var responderSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var initiatorTownId = TestEnvironment.CreateRegisteredObject<Town>();
        var responderTownId = TestEnvironment.CreateRegisteredObject<Town>();

        // Prisoners are Heroes, but the prison roster (and the trade resolution) works on the Hero's
        // unique CharacterObject. The offer must reference the prisoner by that CharacterObject's id,
        // not the Hero's id - resolved below.
        string initiatorPrisonerCharacterId = null;
        string responderPrisonerCharacterId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(initiatorPrisonerId, out var initiatorPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderPrisonerId, out var responderPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(initiatorSettlementId, out var initiatorSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(responderSettlementId, out var responderSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(initiatorTownId, out var initiatorTown));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(responderTownId, out var responderTown));

            initiatorParty.LeaderHero.Gold = 100;
            responderParty.LeaderHero.Gold = 60;
            initiatorParty.ItemRoster.AddToCounts(initiatorItem, 5);
            responderParty.ItemRoster.AddToCounts(responderItem, 7);
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 6);
            responderParty.MemberRoster.AddToCounts(responderTroop, 8);
            initiatorParty.PrisonRoster.AddToCounts(initiatorPrisoner.CharacterObject, 1);
            responderParty.PrisonRoster.AddToCounts(responderPrisoner.CharacterObject, 1);
            // The CharacterObject is already registered (its own id); reference it by that id. Fall
            // back to registering it if not.
            if (!Server.ObjectManager.TryGetId(initiatorPrisoner.CharacterObject, out initiatorPrisonerCharacterId))
                Assert.True(Server.ObjectManager.AddExisting(initiatorPrisonerCharacterId = "InitiatorPrisonerCharacter", initiatorPrisoner.CharacterObject));
            if (!Server.ObjectManager.TryGetId(responderPrisoner.CharacterObject, out responderPrisonerCharacterId))
                Assert.True(Server.ObjectManager.AddExisting(responderPrisonerCharacterId = "ResponderPrisonerCharacter", responderPrisoner.CharacterObject));
            SetupFief(initiatorSettlement, initiatorTown, initiatorParty);
            SetupFief(responderSettlement, responderTown, responderParty);
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData(initiatorItemId, null, itemModifierNull: true), 2)
            },
            new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorTroopId), 4, 0, 0) },
            offeredGold: 25,
            offeredFiefs: new[] { initiatorSettlementId },
            offeredPrisoners: new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorPrisonerCharacterId), 1, 0, 0) })));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData(responderItemId, null, itemModifierNull: true), 3)
            },
            new[] { new TroopRosterElementData(client2.GetHandle<CharacterObject>(responderTroopId), 5, 0, 0) },
            offeredGold: 10,
            offeredFiefs: new[] { responderSettlementId },
            offeredPrisoners: new[] { new TroopRosterElementData(client2.GetHandle<CharacterObject>(responderPrisonerCharacterId), 1, 0, 0) })));

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(initiatorPrisonerId, out var initiatorPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderPrisonerId, out var responderPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(initiatorSettlementId, out var initiatorSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(responderSettlementId, out var responderSettlement));

            Assert.Equal(85, initiatorParty.LeaderHero.Gold);
            Assert.Equal(75, responderParty.LeaderHero.Gold);

            Assert.Equal(3, GetItemAmount(initiatorParty, initiatorItem));
            Assert.Equal(2, GetItemAmount(responderParty, initiatorItem));
            Assert.Equal(3, GetItemAmount(initiatorParty, responderItem));
            Assert.Equal(4, GetItemAmount(responderParty, responderItem));

            Assert.Equal(2, initiatorParty.MemberRoster.GetElementNumber(initiatorTroop));
            Assert.Equal(4, responderParty.MemberRoster.GetElementNumber(initiatorTroop));
            Assert.Equal(5, initiatorParty.MemberRoster.GetElementNumber(responderTroop));
            Assert.Equal(3, responderParty.MemberRoster.GetElementNumber(responderTroop));

            Assert.Equal(0, initiatorParty.PrisonRoster.GetElementNumber(initiatorPrisoner.CharacterObject));
            Assert.Equal(1, responderParty.PrisonRoster.GetElementNumber(initiatorPrisoner.CharacterObject));
            Assert.Equal(1, initiatorParty.PrisonRoster.GetElementNumber(responderPrisoner.CharacterObject));
            Assert.Equal(0, responderParty.PrisonRoster.GetElementNumber(responderPrisoner.CharacterObject));

            Assert.Equal(responderParty.LeaderHero.Clan, initiatorSettlement.OwnerClan);
            Assert.Equal(initiatorParty.LeaderHero.Clan, responderSettlement.OwnerClan);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PeaceTrade_EnemyLeadersAfterABattleMakePeaceOnAServerWithNoMainHero(bool responderRulesKingdom)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId, responderFactionId) =
            AssignPeaceTradeLeaders(initiatorPartyId, responderPartyId, responderRulesKingdom);

        var pursuerId = JoinBattleAgainstPlayerClan(client1, initiatorPartyId, responderClanId);
        foreach (var instance in Clients.Prepend(Server))
            AssertWarDeclared(instance, initiatorClanId, responderFactionId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initial = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        var tradeText = string.Empty;
        client1.Call(() => WithGlobalStrings(() =>
        {
            PlayerPartyInteractionDialogState.Apply(initial);
            var option = GetRegisteredTradeOption();
            Assert.True(option.RunClickableCondition());
            tradeText = option.Text.ToString();
            Assert.Equal("Let us discuss trade or peace.", tradeText);
            option.RunConsequence(Game.Current);
        }));

        var proposal = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            state => state.Phase == PlayerPartyInteractionPhase.ProposalPending);
        // Capture what each client's trade handler actually passes to the barter screen.
        var barters = new Dictionary<PartyBase, BarterData>();
        var unsubscribe = CaptureOpenedBarters(barters);
        try
        {
            client2.Call(() => WithGlobalStrings(() =>
            {
                PlayerPartyInteractionDialogState.Apply(proposal);
                Assert.Equal(tradeText, PlayerPartyInteractionDialogState.GetDialogText());
                PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.AcceptProposal);
            }));
        }
        finally
        {
            unsubscribe();
        }

        Server.NetworkSentMessages.Clear();
        var initiatorScreen = OfferPeace(client1, initiatorPartyId, barters);
        var responderScreen = OfferPeace(client2, responderPartyId, barters);
        Server.Call(() =>
        {
            // Start a pursuit so the test can verify that peace stops it.
            var pursuer = Server.GetRegisteredObject<MobileParty>(pursuerId);
            var target = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            pursuer.SetMoveEngageParty(target, MobileParty.NavigationType.Default);
            Assert.Equal(AiBehavior.EngageParty, pursuer.DefaultBehavior);
        });

        // The harness normally supplies a main hero even on the dedicated server.
        Server.Call(() => { Game.Current.PlayerTroop = null; });
        client1.Call(() => initiatorScreen.ExecuteOffer());
        client2.Call(() => responderScreen.ExecuteOffer());

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);

        var peaceMade = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        Assert.Equal(initiatorClanId, peaceMade.Faction1Id);
        Assert.Equal(responderFactionId, peaceMade.Faction2Id);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());

        Server.Call(() =>
        {
            Assert.Null(Game.Current.PlayerTroop);
            Assert.Equal(AiBehavior.Hold, Server.GetRegisteredObject<MobileParty>(pursuerId).DefaultBehavior);
        });
        AssertPeaceMade(Server, initiatorClanId, responderFactionId);
        foreach (var syncedClient in Clients)
        {
            Assert.Single(syncedClient.InternalMessages.GetMessages<MakePeaceChanged>(), message =>
                message.Faction1Id == initiatorClanId &&
                message.Faction2Id == responderFactionId);
            AssertPeaceMade(syncedClient, initiatorClanId, responderFactionId);
        }
    }

    [Fact]
    public void BloodFeudTrade_LeadersOfferFromBothSides_AcceptingTradeEndsTheFeudOnBothClans()
    {
        var initiatorFeud = new BloodFeudData { HasBloodFeud = true, ExecutionsReceivedCount = 1 };
        var responderFeud = new BloodFeudData { HasBloodFeud = true, ExecutionsDoneCount = 1 };
        var (client1, client2, _, sessionId, initiatorPartyId, responderPartyId) = StartBloodFeudTrade(initiatorFeud, responderFeud);

        var settlementOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>()
            .Where(message => message.OfferedBloodFeudSettlement)
            .ToArray();
        // Each offer is relayed to both peers
        Assert.Equal(2, settlementOffers.Count(offer => offer.PartyId == initiatorPartyId));
        Assert.Equal(2, settlementOffers.Count(offer => offer.PartyId == responderPartyId));

        Server.NetworkSentMessages.Clear();
        client1.InternalMessages.Clear();
        client2.InternalMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Assert.Equal((false, 0, 0), (initiatorFeud.HasBloodFeud, initiatorFeud.ExecutionsDoneCount, initiatorFeud.ExecutionsReceivedCount));
        Assert.Equal((false, 0, 0), (responderFeud.HasBloodFeud, responderFeud.ExecutionsDoneCount, responderFeud.ExecutionsReceivedCount));
        foreach (var client in new[] { client1, client2 })
        {
            var notice = Assert.Single(client.InternalMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
            Assert.Equal(BloodFeudChangeDetail.SettledByAgreement, notice.Detail);
        }
    }

    [Fact]
    public void BloodFeudTrade_FeudEndingWhileTheTradeIsOpen_RefusesTheWholeTrade()
    {
        var initiatorFeud = new BloodFeudData { HasBloodFeud = true };
        var responderFeud = new BloodFeudData { HasBloodFeud = true };
        var (client1, client2, initiatorHeroId, sessionId, _, _) = StartBloodFeudTrade(initiatorFeud, responderFeud, initiatorOfferedGold: 25);
        int initiatorGold = 0;
        Server.Call(() => initiatorGold = Server.GetRegisteredObject<Hero>(initiatorHeroId).Gold);

        // Settled some other way, like relations improving, before both players accept
        initiatorFeud.HasBloodFeud = false;
        responderFeud.HasBloodFeud = false;
        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        Assert.Equal(PlayerPartyTradeRefusedReason.BloodFeudEnded, ended.TradeRefusedReason);
        Server.Call(() => Assert.Equal(initiatorGold, Server.GetRegisteredObject<Hero>(initiatorHeroId).Gold));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BloodFeudTrade_ClientOffersTheBarterableForBothLeadersOnlyWhileTheirClansFeud(bool hasBloodFeud)
    {
        var (client1, _, initiatorHeroId, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            var initiatorHero = Server.GetRegisteredObject<Hero>(initiatorHeroId);
            using (new AllowedThread())
            {
                initiatorHero.Clan = Server.GetRegisteredObject<Clan>(initiatorClanId);
            }

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[initiatorClanId] = new() { [responderClanId] = new BloodFeudData { HasBloodFeud = hasBloodFeud } };
            // Sends the player their clan's feuds, which the client mirrors onto vanilla's flags
            Server.Resolve<IExecutionCampaignBehaviorInterface>().OnHeroChangedClan(initiatorHero, oldClan: null);
        });
        client1.PumpGameThread();

        client1.Call(() =>
        {
            var offeringPartyIds = GetPartyBarterables<PlayerPartyBloodFeudBarterable>(client1, initiatorPartyId, responderPartyId)
                .Select(barterable => client1.ObjectManager.TryGetId(barterable.OriginalParty, out var partyId) ? partyId : null);

            Assert.Equal(hasBloodFeud ? new[] { initiatorPartyId, responderPartyId } : Array.Empty<string>(), offeringPartyIds);
        });
    }

    [Fact]
    public void PeaceTrade_NonLeaderDoesNotExposeOrApplyPeace()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        ReplaceResponderClanLeader(responderPartyId);
        AssertPeaceBarterablesUnavailable(initiatorPartyId, responderPartyId);

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredPeace: true)));

        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.NotEmpty(relayedOffers);
        Assert.All(relayedOffers, relayedOffer =>
        {
            Assert.Equal(initiatorPartyId, relayedOffer.PartyId);
            Assert.False(relayedOffer.OfferedPeace);
        });

        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredPeace: true)));

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        AssertWarDeclared(Server, initiatorClanId, responderClanId);
    }

    [Fact]
    public void LeaveOption_EndsInteractionAndClearsTracking()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.Left, ended.OutcomeType);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void ConversationRequest_WhilePlayerInteractionActive_IsIgnoredUntilInteractionEnds()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        client1.Call(() => Assert.True(PlayerPartyInteractionDialogState.HasActiveState));
        client1.NetworkSentMessages.Clear();

        PublishConversationRequest(client1, initiatorPartyId, responderPartyId);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkRequestConversation>());

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);
        AssertInteractionStateCleared(client1);
        client1.NetworkSentMessages.Clear();

        PublishConversationRequest(client1, initiatorPartyId, responderPartyId);

        Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
    }

    [Fact]
    public void EndedInteraction_IgnoresDelayedStateForSameSession()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.SessionId == sessionId && state.PartyId == initiatorPartyId);

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);
        AssertInteractionStateCleared(client1);

        client1.SimulateMessage(Server.NetPeer, initialState);

        AssertInteractionStateCleared(client1);
    }

    [Fact]
    public void TradeProposal_DeclinedByResponder_EndsInteraction()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);
    }

    [Fact]
    public void TradeOfferUpdate_RelaysToBothTradersWithoutTradeStates()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData("item-1", null, itemModifierNull: true), 2)
            },
            new[] { new TroopRosterElementData(1, 3, 0, 7) },
            offeredGold: 25,
            offeredFiefs: new[] { "fief-1" },
            offeredPrisoners: new[] { new TroopRosterElementData(2, 1, 0, 0) })));

        // One copy per trader, the other player applies it and the sender's echo clears its acceptance.
        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.Equal(2, relayedOffers.Length);
        var relayedOffer = relayedOffers[0];
        Assert.Equal(sessionId, relayedOffer.SessionId);
        Assert.Equal(initiatorPartyId, relayedOffer.PartyId);
        Assert.Single(relayedOffer.OfferedItems);
        Assert.Equal(2, relayedOffer.OfferedItems[0].Amount);
        Assert.Single(relayedOffer.OfferedTroops);
        Assert.Equal(1u, relayedOffer.OfferedTroops[0].CharacterId);
        Assert.Equal(3, relayedOffer.OfferedTroops[0].Number);
        Assert.Equal(25, relayedOffer.OfferedGold);
        Assert.Single(relayedOffer.OfferedFiefs);
        Assert.Equal("fief-1", relayedOffer.OfferedFiefs[0]);
        Assert.Single(relayedOffer.OfferedPrisoners);
        Assert.Equal(2u, relayedOffer.OfferedPrisoners[0].CharacterId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void TradeOfferUpdate_TroopOffer_AppliesAsOfferedOnOtherClientWithoutSendingBack()
    {
        var (client1, client2, initiatorHeroId, responderHeroId, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var responderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 5);
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        PlayerPartyBarterVM barterVM = null;

        client2.Call(() =>
        {
            Assert.True(client2.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(client2.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(client2.ObjectManager.TryGetObject<Hero>(responderHeroId, out var responderHero));
            Assert.True(client2.ObjectManager.TryGetObject<Hero>(initiatorHeroId, out var initiatorHero));
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));

            var troopRosterElement = new TroopRosterElement(initiatorTroop)
            {
                _number = 5
            };
            var responderBarterable = new PlayerPartyTroopBarterable(
                responderHero, initiatorHero, responderParty, initiatorParty, new TroopRosterElement(responderTroop) { _number = 5 });

            var barterData = new BarterData(responderHero, initiatorHero, responderParty, initiatorParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            barterData.AddBarterable<PlayerPartyTroopBarterGroup>(
                new PlayerPartyTroopBarterable(initiatorHero, responderHero, initiatorParty, responderParty, troopRosterElement),
                false);
            barterData.AddBarterable<PlayerPartyTroopBarterGroup>(responderBarterable, false);

            barterVM = new PlayerPartyBarterVM(barterData, client2.Resolve<IPlayerPartyTradeContext>());

            // client2 offers its own stack first, so the relayed offer is compared against a non empty one.
            var responderItem = Assert.Single(GetAllBarterItems(barterVM), item => item.Barterable == responderBarterable);
            responderBarterable.SetIsOffered(true);
            barterVM.RightOfferList.Add(responderItem);
        });
        client2.PumpGameThread();

        Assert.Single(client2.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Server.NetworkSentMessages.Clear();
        client2.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorTroopId), 4, 0, 0) })));

        client2.Call(() =>
        {
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var registeredTroop));

            Assert.NotNull(barterVM);

            var troopItem = Assert.Single(
                GetAllBarterItems(barterVM),
                item => item.Barterable is PlayerPartyTroopBarterable troopBarterable &&
                        ReferenceEquals(troopBarterable.TroopRosterElement.Character, registeredTroop));

            Assert.True(troopItem.IsOffered);
            Assert.Equal(4, troopItem.CurrentOfferedAmount);
        });
        client2.PumpGameThread();

        // Applying the other player's offer runs SendOffer for every amount, which must not send an offer back.
        Assert.Empty(client2.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
    }

    [Fact]
    public void TradeOfferUpdate_ItemGoldAndFiefOffer_ShowsTheSameAmountsOnTheOtherClient()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var modifierId = string.Empty;
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetId(new ItemModifier(), out modifierId)));
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        // Barter items show a name, an encyclopedia link and a fief image, which registered test objects and the harness campaign lack.
        foreach (var client in new[] { client1, client2 })
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(client.ObjectManager.TryGetObject<Town>(townId, out var town));

                item.Name = new TextObject("Trade item");
                settlement._name = new TextObject("Trade fief");
                settlement.SetSettlementComponent(town);
                Campaign.Current.EncyclopediaManager ??= new TaleWorlds.CampaignSystem.Encyclopedia.EncyclopediaManager();
                Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            });
        }

        PlayerPartyBarterVM responderScreen = null!;
        RunOnBarterScreen(
            client2,
            responderPartyId,
            initiatorPartyId,
            barterData => AddInitiatorItemGoldAndFief(client2, barterData, initiatorIsOfferer: false, itemId, modifierId, settlementId),
            barterVM => responderScreen = barterVM);

        RunOnBarterScreen(
            client1,
            initiatorPartyId,
            responderPartyId,
            barterData => AddInitiatorItemGoldAndFief(client1, barterData, initiatorIsOfferer: true, itemId, modifierId, settlementId),
            barterVM =>
            {
                OfferLocalItem(barterVM, barterVM.RightItemList.Single(item => IsModifiedStack(item.Barterable)), 3);
                OfferLocalItem(barterVM, barterVM.RightGoldList.Single(), 25);
                OfferLocalItem(barterVM, barterVM.RightFiefList.Single(), 1);
                // Sent inside the call, so client2 applies it while fiefs go unvalued.
                client1.Resolve<IPlayerPartyTradeSender>().Flush();
            },
            // Every amount change values the offer, and the harness has no map to value a fief on.
            disabledMethods: new[] { AccessTools.Method(typeof(FiefBarterable), nameof(FiefBarterable.GetUnitValueForFaction)) });

        client2.Call(() =>
        {
            var items = GetAllBarterItems(responderScreen).Distinct().ToArray();
            var modifiedStack = items.Single(item => IsModifiedStack(item.Barterable));
            var plainStack = items.Single(item => item.Barterable is ItemBarterable && !IsModifiedStack(item.Barterable));
            var gold = items.Single(item => item.Barterable is GoldBarterable);
            var fief = items.Single(item => item.Barterable is FiefBarterable);

            Assert.True(modifiedStack.IsOffered);
            Assert.Equal(3, modifiedStack.CurrentOfferedAmount);
            Assert.False(plainStack.IsOffered);
            Assert.True(gold.IsOffered);
            Assert.Equal(25, gold.CurrentOfferedAmount);
            Assert.True(fief.IsOffered);
            Assert.Equal(1, fief.CurrentOfferedAmount);
        });
        // Drains the flush the applied amounts scheduled.
        client2.PumpGameThread();
    }

    [Fact]
    public void OfferFlush_LargeBarterSetup_SendsNothing_ThenOneOfferPerChange()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 50, barterVM =>
        {
            // Every barter item's constructor runs SendOffer, but nothing is offered yet.
            client1.Resolve<IPlayerPartyTradeSender>().Flush();
            Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());

            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            item.CurrentOfferedAmount = 3;
        });

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(3, Assert.Single(offer.OfferedTroops).Number);
    }

    [Fact]
    public void OfferFlush_TransferAll_SendsOneOfferWithEveryStack()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 50, barterVM =>
            barterVM.ExecuteTransferAllRightTroop());

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(50, offer.OfferedTroops.Length);
        Assert.All(offer.OfferedTroops, troop => Assert.Equal(TroopStackSize, troop.Number));
    }

    [Fact]
    public void TradeAccept_AfterUnflushedOfferChange_ReachesServerAfterTheOffer()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            OfferFirstTroopStack(barterVM).CurrentOfferedAmount = 3;
            barterVM.ExecuteOffer();
        });
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        // An offer arriving after the accept would clear it, and the responder's accept alone wouldnt end the trade.
        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        var relayedOffer = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().Last();
        Assert.Equal(3, Assert.Single(relayedOffer.OfferedTroops).Number);
    }

    [Fact]
    public void TradeAccept_AgainAfterEditingTheAcceptedOfferInOneFrame_KeepsTheNewAccept()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            barterVM.ExecuteOffer();
            item.CurrentOfferedAmount = 3;
            barterVM.ExecuteOffer();
        });
        Assert.True(client1.Resolve<IPlayerPartyTradeContext>().LocalAccepted);
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        var relayedOffer = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().Last();
        Assert.Equal(3, Assert.Single(relayedOffer.OfferedTroops).Number);
    }

    [Fact]
    public void TradeCancel_AfterEditingTheAcceptedOfferInOneFrame_EndsTheTrade()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            barterVM.ExecuteOffer();
            item.CurrentOfferedAmount = 3;
            barterVM.ExecuteCancel();
        });

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
    }

    [Fact]
    public void OfferFlush_NextTrade_SetupSendsNothing_ThenSendsTheOffer()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var troopIds = CreateTroops(1);
        var firstSessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        RunOnInitiatorBarterScreen(parties, troopIds, barterVM =>
            OfferFirstTroopStack(barterVM));
        Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        SubmitOption(client1, firstSessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);

        Server.NetworkSentMessages.Clear();
        var secondSessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopIds, barterVM =>
        {
            // The new trade opens with nothing offered, so its setup compares against an empty offer, not the last trade's.
            client1.Resolve<IPlayerPartyTradeSender>().Flush();
            Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());

            OfferFirstTroopStack(barterVM).CurrentOfferedAmount = 2;
        });

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(secondSessionId, offer.SessionId);
    }

    [Fact]
    public void TradeOpen_AfterRosterChangeInTheSameTick_BuildsBarterFromCurrentCounts()
    {
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        TestEnvironment.FlushCoalescer();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);

        // Stays in the coalescer like food consumption from the tick the responder accepts in.
        var serverGrain = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.ItemRoster.AddToCounts(DefaultItems.Grain, 2);
            serverGrain = initiatorParty.ItemRoster.GetItemNumber(DefaultItems.Grain);
        });

        var openedGrain = new List<int>();
        var unsubscribes = new[] { client1, client2 }
            .Select(trader => CaptureOpenedGrain(trader, initiatorPartyId, openedGrain))
            .ToArray();

        try
        {
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        }
        finally
        {
            foreach (var unsubscribe in unsubscribes)
                unsubscribe();
        }

        // Each trader opens its own barter screen.
        Assert.Equal(new[] { serverGrain, serverGrain }, openedGrain);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TradeOfferUpdate_AfterEitherPlayerAccepts_ClearsAcceptanceWithoutTradeStates(
        bool initiatorAccepted,
        bool initiatorUpdates)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        var acceptingClient = initiatorAccepted ? client1 : client2;
        var otherClient = initiatorAccepted ? client2 : client1;
        var updatingClient = initiatorUpdates ? client1 : client2;
        var updaterPartyId = initiatorUpdates ? initiatorPartyId : responderPartyId;

        var acceptingTrade = acceptingClient.Resolve<IPlayerPartyTradeContext>();
        var otherTrade = otherClient.Resolve<IPlayerPartyTradeContext>();

        acceptingClient.Call(() => acceptingClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        Assert.True(acceptingTrade.LocalAccepted);
        Assert.False(acceptingTrade.RemoteAccepted);
        Assert.False(otherTrade.LocalAccepted);
        Assert.True(otherTrade.RemoteAccepted);

        Server.NetworkSentMessages.Clear();
        updatingClient.Call(() => updatingClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            updaterPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData("item-1", null, itemModifierNull: true), 2)
            },
            Array.Empty<TroopRosterElementData>())));

        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.NotEmpty(relayedOffers);
        Assert.All(relayedOffers, offer => Assert.Equal(updaterPartyId, offer.PartyId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.False(acceptingTrade.LocalAccepted);
        Assert.False(acceptingTrade.RemoteAccepted);
        Assert.False(otherTrade.LocalAccepted);
        Assert.False(otherTrade.RemoteAccepted);

        // The first acceptance was cleared, so the other player's accept alone doesnt end the trade.
        otherClient.Call(() => otherClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
    }

    [Fact]
    public void TradeCancel_EndsInteractionAndAllowsNewInteraction()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(sessionId, ended.SessionId);
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);

        Server.NetworkSentMessages.Clear();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var restarted = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single();
        Assert.NotEqual(sessionId, restarted.SessionId);
        Assert.Equal(initiatorPartyId, restarted.InitiatorPartyId);
        Assert.Equal(responderPartyId, restarted.ResponderPartyId);
    }

    [Fact]
    public void HostileDemand_SelectedByInitiator_ShowsOfferPromptAndResponderChoices()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.HostileDemand, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.HostileDemand, initialState.EnabledOptions);

        Server.NetworkSentMessages.Clear();
        SubmitDialogOption(client1, initialState, PlayerPartyInteractionOption.HostileDemand);

        var confirmState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.HostileDemandConfirm);
        Assert.Equal(PlayerPartyInteractionProposal.HostileDemand, confirmState.Proposal);
        Assert.Equal(
            new[]
            {
                PlayerPartyInteractionOption.ConfirmHostileDemand,
                PlayerPartyInteractionOption.CancelHostileDemand
            },
            confirmState.Options);

        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.HostileDemandConfirm, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal("Eh? What do you want?", PlayerPartyInteractionDialogState.GetDialogText());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ConfirmHostileDemand));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelHostileDemand));
        });

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmHostileDemand);

        var demandStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(demandStates, s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForResponse &&
            s.Proposal == PlayerPartyInteractionProposal.HostileDemand);

        var responderState = demandStates.Single(s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.HostileDemandPending);
        Assert.Equal(PlayerPartyInteractionProposal.HostileDemand, responderState.Proposal);
        Assert.Equal(
            new[]
            {
                PlayerPartyInteractionOption.RefuseHostileDemand,
                PlayerPartyInteractionOption.YieldHostileDemand
            },
            responderState.Options);
        Assert.Equal(
            new[]
            {
                PlayerPartyInteractionOption.RefuseHostileDemand,
                PlayerPartyInteractionOption.YieldHostileDemand
            },
            responderState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.Leave, responderState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.AcceptProposal, responderState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.DeclineProposal, responderState.Options);

        client2.SimulateMessage(Server.NetPeer, responderState);
        client2.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.HostileDemandPending, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal("I offer you one chance to surrender or die", PlayerPartyInteractionDialogState.GetDialogText());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.RefuseHostileDemand));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.YieldHostileDemand));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.YieldHostileDemand));
            Assert.False(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
        });
    }

    [Fact]
    public void HostileDemand_ResponderCannotRefuseBeforeInitiatorConfirms()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.RefuseHostileDemand);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());
    }

    [Fact]
    public void HostileDemand_SameFaction_IsVisibleButDisabled()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignSameClan(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.HostileDemand, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.HostileDemand, initialState.EnabledOptions);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
    }

    [Fact]
    public void HostileDemand_ResponderRefuses_DeclaresWarAndStartsEncounterMapEvent()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmHostileDemand);

        SetMainParty(client1, initiatorPartyId);
        SetMainParty(client2, responderPartyId);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.RefuseHostileDemand, MapEventDisabledMethods);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.HostileDemandAccepted, ended.OutcomeType);

        var warDeclared = Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>().Single();
        Assert.Equal(initiatorClanId, warDeclared.Faction1Id);
        Assert.Equal(responderClanId, warDeclared.Faction2Id);

        var hostileEncounterStarted = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>().Single();
        Assert.Equal(sessionId, hostileEncounterStarted.SessionId);
        Assert.Equal(initiatorPartyId, hostileEncounterStarted.AttackerPartyId);
        Assert.Equal(responderPartyId, hostileEncounterStarted.DefenderPartyId);

        AssertWarDeclared(Server, initiatorClanId, responderClanId);
        AssertHostileEncounterMapEvent(Server, hostileEncounterStarted.MapEventId, initiatorPartyId, responderPartyId);
        foreach (var syncedClient in Clients)
        {
            Assert.Contains(syncedClient.InternalMessages.GetMessages<DeclareWarChanged>(), message =>
                message.Faction1Id == initiatorClanId &&
                message.Faction2Id == responderClanId);
            AssertWarDeclared(syncedClient, initiatorClanId, responderClanId);
            AssertHostileEncounterMapEvent(syncedClient, hostileEncounterStarted.MapEventId, initiatorPartyId, responderPartyId);
        }

        EnableHeadlessEncounterFinish(client1);
        EnableHeadlessEncounterFinish(client2);
        client1.Call(() =>
        {
            Assert.True(client1.ObjectManager.TryGetObject<MapEvent>(hostileEncounterStarted.MapEventId, out var mapEvent));
            client1.Resolve<IMessageBroker>().Publish(this, new MapEventFinalizeAttempted(mapEvent));
        }, HostileEncounterFinalizeDisabledMethods());

        AssertHostileEncounterTornDown(client1, initiatorPartyId);
        AssertHostileEncounterTornDown(client2, responderPartyId);
    }

    [Fact]
    public void PracticeBattle_AcceptedByResponder_StartsPracticeMapEventWithoutWar()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        // Each clan needs its own leader: the relation and the attack's penalty read the responder's faction leader.
        var (initiatorClanId, responderClanId, _) = AssignPeaceTradeLeaders(initiatorPartyId, responderPartyId, responderRulesKingdom: false);
        int InitiatorRelationToResponderLeader()
        {
            var relation = 0;
            Server.Call(() =>
            {
                var initiatorLeader = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).LeaderHero;
                var responderFactionLeader = Server.GetRegisteredObject<PartyBase>(responderPartyId).MapFaction.Leader;
                Assert.NotNull(Campaign.Current.Models.DiplomacyModel);
                Assert.NotNull(initiatorLeader);
                Assert.NotNull(responderFactionLeader);
                relation = initiatorLeader.GetRelation(responderFactionLeader);
            });
            return relation;
        }
        var relationBefore = InitiatorRelationToResponderLeader();
        Server.NetworkSentMessages.Clear();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);

        using var talkCloses = RecordTalkCloses();
        // Both clients share one static dialogue state, so the initiator's deliveries are held back until the
        // responder's proposal and cleanup have been checked on their own.
        var router = Server.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client1.NetPeer);
        try
        {
            SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(), s =>
                s.PartyId == responderPartyId &&
                s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
                s.Proposal == PlayerPartyInteractionProposal.PracticeBattle);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(), s =>
                s.PartyId == initiatorPartyId &&
                s.Phase == PlayerPartyInteractionPhase.WaitingForResponse);
            client2.Call(() =>
            {
                Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
                Assert.Equal(responderPartyId, PlayerPartyInteractionDialogState.PartyId);
                Assert.Equal(PlayerPartyInteractionPhase.ProposalPending, PlayerPartyInteractionDialogState.Phase);
                Assert.Equal(PlayerPartyInteractionProposal.PracticeBattle, PlayerPartyInteractionDialogState.Proposal);
                Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.AcceptProposal));
            });

            SetMainParty(client1, initiatorPartyId);
            SetMainParty(client2, responderPartyId);
            MarkTalkOpened(client1, sessionId);
            MarkTalkOpened(client2, sessionId);
            // The outcome reaches the initiator a second after its waiting state, so each is checked on its own.
            router.SetLatency(Server.NetPeer, client1.NetPeer, TimeSpan.FromSeconds(1));
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
            AssertTalkEnded(client2, sessionId);
            client1.Call(() => Assert.Contains(sessionId, OpenedTalkSessions(client1)));
        }
        finally
        {
            router.ClearLatency(Server.NetPeer, client1.NetPeer);
            router.ResumeLink(Server.NetPeer, client1.NetPeer);
        }
        client1.Call(() =>
        {
            Assert.True(router.DrainReady() > 0);
            Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
            Assert.Equal(initiatorPartyId, PlayerPartyInteractionDialogState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.WaitingForResponse, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal(PlayerPartyInteractionProposal.PracticeBattle, PlayerPartyInteractionDialogState.Proposal);
        }, MapEventDisabledMethods);
        client1.Call(() => Assert.True(router.AdvanceBy(TimeSpan.FromSeconds(1)) > 0), MapEventDisabledMethods);
        AssertTalkEnded(client1, sessionId);

        Assert.Equal(
            PlayerPartyInteractionOutcomeType.PracticeBattleAccepted,
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>().Single();
        // The outcome goes out first, so each client ends the talk before it opens the battle.
        var sent = Server.NetworkSentMessages.ToList();
        Assert.True(sent.FindIndex(message => message is NetworkPlayerPartyInteractionEnded) <
                    sent.FindIndex(message => message is NetworkPlayerPartyHostileEncounterStarted));
        // Each party was already in the battle when its opened talk ended, so no talk close touched that battle.
        Assert.Equal(0, talkCloses.Count);
        AssertHostileEncounterMapEvent(Server, started.MapEventId, initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(started.MapEventId, out var mapEvent));
            Assert.True(Server.Resolve<IPracticeBattleRegistry>().IsPractice(mapEvent));

            // Attacking in it is no hostile action either.
            MapEventHostileActionConsequences.Apply(mapEvent, mapEvent.AttackerSide.LeaderParty, "practice battle test");
        });
        // From the request through the attack: no war went out and the relation did not change.
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>());
        Assert.Equal(relationBefore, InitiatorRelationToResponderLeader());
        AssertPeaceMade(Server, initiatorClanId, responderClanId);
        foreach (var client in new[] { client1, client2 })
        {
            AssertHostileEncounterMapEvent(client, started.MapEventId, initiatorPartyId, responderPartyId);
            AssertPeaceMade(client, initiatorClanId, responderClanId);
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(started.MapEventId, out var mapEvent));
                Assert.True(client.Resolve<IPracticeBattleRegistry>().IsPractice(mapEvent));
            });
        }
    }

    [Fact]
    public void PracticeBattle_SameClan_IsOffered()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignSameClan(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);
    }

    [Fact]
    public void PracticeBattle_AtWar_IsNotOffered()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        MakePartiesHostile(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.PracticeBattle, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);
    }

    [Fact]
    public void PracticeBattle_TurnedOffByTheHost_IsShownDisabledWithTheReason_AndFollowsTheHostDuringTheTalk()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        WithModOptions(new ModOptionsData(), () =>
        {
            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
                s.PartyId == initiatorPartyId &&
                s.Phase == PlayerPartyInteractionPhase.InitialOptions);
            Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.Options);
            // Both clients share one static dialogue state, and the responder's arrived last.
            client1.Call(() => PlayerPartyInteractionDialogState.Apply(initialState));
            AssertDisabledByTheHost();

            HostSetsPracticeBattles(true);
            client1.Call(() => Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PracticeBattle)));

            HostSetsPracticeBattles(false);
            AssertDisabledByTheHost();

            // A click made just before the host turned it off still arrives, and its dialogue already waits for an answer.
            SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle, MapEventDisabledMethods);
            AssertPracticeBattleUnavailable(initialState.SessionId, initiatorPartyId, responderPartyId, client1, client2);
        });

        void HostSetsPracticeBattles(bool enabled)
        {
            Server.Call(() =>
            {
                ModConfigProvider.ModOptions = new ModOptions(ModConfigProvider.ModOptions, practiceBattlesEnabled: enabled);
                Server.Resolve<IMessageBroker>().Publish(this, new ModConfigApplied(ModConfigProvider.ModOptions));
            });
            PumpServerAndClients();
        }

        void AssertDisabledByTheHost() => client1.Call(() => WithGlobalStrings(() =>
        {
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PracticeBattle, out var explanation));
            Assert.Equal("The host needs to turn on practice battles.", explanation.ToString());
        }));
    }

    [Fact]
    public void NewInitialOptions_KeepTheChoicesTheClientHasOpen_AndCancelShowsThem()
    {
        Clients.First().Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(InitialState(practiceEnabled: true));
            PlayerPartyInteractionDialogState.ShowMarriageOptions();

            PlayerPartyInteractionDialogState.Apply(InitialState(practiceEnabled: false));
            Assert.Equal(PlayerPartyInteractionPhase.MarriageOptions, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.CancelMarriage));

            PlayerPartyInteractionDialogState.CancelMarriageOptions();
            Assert.Equal(PlayerPartyInteractionPhase.InitialOptions, PlayerPartyInteractionDialogState.Phase);
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PracticeBattle));

            PlayerPartyInteractionDialogState.ShowServiceOptions();
            PlayerPartyInteractionDialogState.Apply(InitialState(practiceEnabled: true));
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
        });

        NetworkPlayerPartyInteractionState InitialState(bool practiceEnabled)
        {
            var others = new[]
            {
                PlayerPartyInteractionOption.ProposeMarriage,
                PlayerPartyInteractionOption.OfferServices,
                PlayerPartyInteractionOption.Leave
            };
            var options = others.Append(PlayerPartyInteractionOption.PracticeBattle).ToArray();
            return new NetworkPlayerPartyInteractionState("talk", "asker", "asked", "Asked", PlayerPartyInteractionPhase.InitialOptions,
                PlayerPartyInteractionProposal.None, options, isInitiator: true, enabledOptions: practiceEnabled ? options : others);
        }
    }

    [Fact]
    public void PracticeBattle_WarStartedDuringTheTalk_EndsTheTalkForBothAtTheAsk()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var clans = AssignDistinctClans(initiatorPartyId, responderPartyId);
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        StartWar(clans);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle, MapEventDisabledMethods);

        AssertPracticeBattleUnavailable(sessionId, initiatorPartyId, responderPartyId, client1, client2);
    }

    [Fact]
    public void PracticeBattle_WarStartedBeforeTheAnswer_TellsBothPlayersAndStartsNoBattle()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var clans = AssignDistinctClans(initiatorPartyId, responderPartyId);
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);

        StartWar(clans);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);

        AssertPracticeBattleUnavailable(sessionId, initiatorPartyId, responderPartyId, client1, client2);
    }

    private void StartWar((string InitiatorClanId, string ResponderClanId) clans)
        => Server.Call(() => VillageHostileFactionStanceHelper.ApplyWarStance(
            Server.GetRegisteredObject<Clan>(clans.InitiatorClanId), Server.GetRegisteredObject<Clan>(clans.ResponderClanId)));

    [Fact]
    public void PracticeBattle_Eligibility_RefusesUnavailableParties()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        // Call inside Server.Call.
        bool CanStartFor(string initiatorId, string responderId) => Server.Resolve<IPlayerPartyHostileEncounterService>()
            .CanStartPracticeBattle(Server.GetRegisteredObject<PartyBase>(initiatorId), Server.GetRegisteredObject<PartyBase>(responderId));
        bool CanStart() => CanStartFor(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.True(CanStart());
            Assert.False(CanStartFor(initiatorPartyId, initiatorPartyId));
            WithModOptions(new ModOptionsData { PracticeBattlesEnabled = false }, () => Assert.False(CanStart()));

            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            try
            {
                DefaultMobilePartyAIModelPatches.PreventAttacksUntil(
                    initiator,
                    responder,
                    Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32));
                Assert.False(CanStart());
            }
            finally
            {
                DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(initiator);
            }

            responder.CurrentSettlement = Server.GetRegisteredObject<Settlement>(settlementId);
            Assert.False(CanStart());
            responder.CurrentSettlement = null;

            using (new AllowedThread()) initiator.IsCurrentlyAtSea = true;
            Assert.False(CanStart());
            using (new AllowedThread()) initiator.IsCurrentlyAtSea = false;
            Assert.True(CanStart());

            foreach (var leader in new[] { initiator.LeaderHero, responder.LeaderHero })
            {
                leader.HitPoints = 1;
                Assert.False(CanStart());
                leader.HitPoints = 100;
                Assert.True(CanStart());
            }
        });

        CreateSyncedSiege(GetMobilePartyId(Server, responderPartyId));
        Server.Call(() =>
        {
            Assert.False(CanStart());
            Assert.False(CanStartFor(responderPartyId, initiatorPartyId));
            using (new AllowedThread()) Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty._besiegerCamp = null;
            Assert.True(CanStart());
        });

        // Attached parties fight on their leader's side: none of them may be at war with the other side, or start a battle itself.
        var aiMemberId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (_, playerMemberId) = CreatePlayerHeroParty("PracticeArmyMember");
        var enemyClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            var army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), responder, Army.ArmyTypes.Patrolling);
            var aiMember = Server.GetRegisteredObject<MobileParty>(aiMemberId);
            var playerMember = Server.GetRegisteredObject<MobileParty>(playerMemberId);
            aiMember.Army = army;
            aiMember.AttachedTo = responder;
            Assert.True(CanStart());
            playerMember.Army = army;
            playerMember.AttachedTo = responder;
            Assert.True(CanStart());
            Assert.False(Server.Resolve<IPlayerPartyHostileEncounterService>()
                .CanStartPracticeBattle(playerMember.Party, Server.GetRegisteredObject<PartyBase>(initiatorPartyId)));

            var enemyClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyClan, Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MapFaction);
            foreach (var member in new[] { aiMember, playerMember })
            {
                var clan = member.ActualClan;
                member.ActualClan = enemyClan;
                Assert.False(CanStart());
                Assert.False(CanStartFor(responderPartyId, initiatorPartyId));
                member.ActualClan = clan;
                Assert.True(CanStart());
            }
        }, MapEventDisabledMethods);

        CreateServerMapEvent(attackerId: GetMobilePartyId(Server, responderPartyId));
        Server.Call(() => Assert.False(CanStart()));
    }

    [Fact]
    public void PracticeBattle_IsAlreadyMarkedWhenItPublishesPlayerJoinedBattle()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var markedWhenPublished = new List<bool>();
        Server.Call(() =>
        {
            // Reinforcement starts from this, published as the battle starts, so the mark must already be on it.
            var practiceBattles = Server.Resolve<IPracticeBattleRegistry>();
            var broker = Server.Resolve<IMessageBroker>();
            // The broker holds subscriptions weakly, so this reference keeps it alive until it is removed.
            Action<MessagePayload<PlayerJoinedBattle>> recordMark = payload =>
                markedWhenPublished.Add(practiceBattles.IsPractice(payload.Who as MapEvent));
            broker.Subscribe(recordMark);
            try
            {
                Assert.True(Server.Resolve<IPlayerPartyHostileEncounterService>()
                    .TryPreparePracticeBattle("practice", initiatorPartyId, responderPartyId, out _));
            }
            finally
            {
                broker.Unsubscribe(recordMark);
            }
        }, MapEventDisabledMethods);

        Assert.Equal(new[] { true }, markedWhenPublished);
    }

    // Each player hears Unavailable once for the session; no battle starts or holds either party, and no war goes out.
    private void AssertPracticeBattleUnavailable(string sessionId, string initiatorPartyId, string responderPartyId,
        params EnvironmentInstance[] players)
    {
        foreach (var player in players)
        {
            var ended = Assert.Single(player.InternalMessages.GetMessages<NetworkPlayerPartyInteractionEnded>(),
                message => message.SessionId == sessionId);
            Assert.Equal(PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable, ended.OutcomeType);
            Assert.Empty(player.InternalMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());
        }
        Server.Call(() =>
        {
            Assert.Null(Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MapEvent);
            Assert.Null(Server.GetRegisteredObject<PartyBase>(responderPartyId).MapEvent);
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>());
    }

    [Fact]
    public void PracticeBattle_DeclinedByResponder_StartsNoBattle()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
        Server.NetworkSentMessages.Clear();
        SetMainParty(client1, initiatorPartyId);
        SetMainParty(client2, responderPartyId);
        MarkTalkOpened(client1, sessionId);
        MarkTalkOpened(client2, sessionId);
        using var talkCloses = RecordTalkCloses();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        Assert.Equal(
            PlayerPartyInteractionOutcomeType.PracticeBattleDeclined,
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());
        // With no battle, each player's opened talk closes its encounter.
        Assert.Equal(1, talkCloses.CountFor(client1));
        Assert.Equal(1, talkCloses.CountFor(client2));
    }

    [Fact]
    public void PracticeBattle_StartedOnAnUninvolvedClient_IsMarkedThereWithoutPullingItIn()
    {
        var (_, bystander, initiatorPartyId, bystanderPartyId) = CreateTwoPlayerParties();
        // The responder's player has no client here, so the second client controls neither party in the battle.
        var responderPartyId = GetPartyBaseId(Server, CreatePlayerHeroParty("PracticeResponder").partyId);
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        SetMainParty(bystander, bystanderPartyId);

        string mapEventId = null!;
        Server.Call(() =>
        {
            var service = Server.Resolve<IPlayerPartyHostileEncounterService>();
            Assert.True(service.TryPreparePracticeBattle("practice", initiatorPartyId, responderPartyId, out mapEventId));
            service.SendPracticeBattleStarted("practice", initiatorPartyId, responderPartyId, mapEventId);
        }, MapEventDisabledMethods);
        bystander.PumpGameThread();

        // Marked before this player ever asks to help, and neither side holds its party.
        foreach (var instance in new[] { bystander, Server })
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(mapEventId);
                Assert.True(instance.Resolve<IPracticeBattleRegistry>().IsPractice(mapEvent));
                Assert.Null(instance.GetRegisteredObject<PartyBase>(bystanderPartyId).MapEventSide);
            });
        }
    }

    // A headless client cannot show the map conversation, so this records the session as opened, as a shown talk is.
    private static void MarkTalkOpened(EnvironmentInstance client, string sessionId)
        => client.Call(() => OpenedTalkSessions(client).Add(sessionId));

    // That client let go of the opened session and cleared its dialogue.
    private static void AssertTalkEnded(EnvironmentInstance client, string sessionId)
    {
        client.Call(() => Assert.DoesNotContain(sessionId, OpenedTalkSessions(client)));
        AssertInteractionStateCleared(client);
    }

    // The sessions that client's handler has shown a talk for; use it inside that client's Call.
    private static HashSet<string> OpenedTalkSessions(EnvironmentInstance client)
        => (HashSet<string>)AccessTools.Field(typeof(PlayerPartyInteractionHandler), "openedConversationSessionIds")
            .GetValue(client.Resolve<PlayerPartyInteractionHandler>());

    // Records, without running it, each client's close of the encounter its ended talk ran in.
    private static MethodCallRecorder RecordTalkCloses()
        => new(AccessTools.Method(typeof(PlayerPartyInteractionHandler), "CloseLocalPlayerPartyEncounter"));

    [Fact]
    public void PvpBlockLeave_AtWar_HidesAndIgnoresResponderLeave_UntilPeaceGivesItBack()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);

        WithPvpRules(blockLeave: true, responseTimerSeconds: 0, () =>
        {
            var handler = Server.Resolve<PlayerPartyInteractionHandler>();
            var start = DateTime.UtcNow;
            Server.Call(() => handler.UtcNow = () => start);

            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
            var responderState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s => s.PartyId == responderPartyId);
            Assert.Equal(PlayerPartyInteractionPhase.WaitingForProposal, responderState.Phase);
            Assert.Empty(responderState.Options);

            Server.NetworkSentMessages.Clear();
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.Leave);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Clan>(initiatorClanId, out var initiatorClan));
                Assert.True(Server.ObjectManager.TryGetObject<Clan>(responderClanId, out var responderClan));
                MakePeaceAction.Apply(initiatorClan, responderClan);
                handler.CheckPvpRules(start);
            });
            var peaceState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single();
            Assert.Equal(responderPartyId, peaceState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.WaitingForProposal, peaceState.Phase);
            Assert.Equal(new[] { PlayerPartyInteractionOption.Leave }, peaceState.Options);
            Assert.Equal(new[] { PlayerPartyInteractionOption.Leave }, peaceState.EnabledOptions);

            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.Leave);
            Assert.Equal(
                PlayerPartyInteractionOutcomeType.Left,
                Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        });
    }

    [Theory]
    [InlineData(true, false, false, 30, PlayerPartyInteractionOutcomeType.Left)]
    [InlineData(true, true, false, 30, PlayerPartyInteractionOutcomeType.HostileDemandAccepted)]
    [InlineData(false, true, false, 30, PlayerPartyInteractionOutcomeType.Left)]
    [InlineData(true, false, true, 0, PlayerPartyInteractionOutcomeType.Left)]
    public void PvpRules_EndMeetingNobodyAnswered_After30Seconds_WithBattleOnlyForADemandAtWar(
        bool atWar,
        bool demandConfirmed,
        bool blockLeave,
        int responseTimerSeconds,
        PlayerPartyInteractionOutcomeType expectedOutcome)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        if (atWar)
            MakePartiesHostile(initiatorPartyId, responderPartyId);
        else
            AssignDistinctClans(initiatorPartyId, responderPartyId);

        WithPvpRules(blockLeave, responseTimerSeconds, () =>
        {
            // Held, so every state stamp and the server's own tick read the same time.
            var handler = Server.Resolve<PlayerPartyInteractionHandler>();
            var start = DateTime.UtcNow;
            Server.Call(() => handler.UtcNow = () => start);

            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
            if (demandConfirmed)
            {
                SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);
                SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmHostileDemand);
            }

            SetMainParty(client1, initiatorPartyId);
            SetMainParty(client2, responderPartyId);
            Server.NetworkSentMessages.Clear();

            Server.Call(() => handler.CheckPvpRules(start.AddSeconds(29)), MapEventDisabledMethods);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

            Server.Call(() => handler.CheckPvpRules(start.AddSeconds(30)), MapEventDisabledMethods);
            Assert.Equal(expectedOutcome, Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
            Assert.Equal(
                expectedOutcome == PlayerPartyInteractionOutcomeType.HostileDemandAccepted ? 1 : 0,
                Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>().Count());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>());
        });
    }

    [Fact]
    public void PvpResponseTimer_StartsAgainAfterAnAnswer()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        MakePartiesHostile(initiatorPartyId, responderPartyId);

        WithPvpRules(blockLeave: false, responseTimerSeconds: 30, () =>
        {
            var handler = Server.Resolve<PlayerPartyInteractionHandler>();
            var start = DateTime.UtcNow;
            Server.Call(() => handler.UtcNow = () => start);

            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
            SetMainParty(client1, initiatorPartyId);
            SetMainParty(client2, responderPartyId);

            Server.Call(() => handler.UtcNow = () => start.AddSeconds(20));
            SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);
            SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmHostileDemand);
            Server.NetworkSentMessages.Clear();

            Server.Call(() => handler.CheckPvpRules(start.AddSeconds(30)), MapEventDisabledMethods);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

            Server.Call(() => handler.CheckPvpRules(start.AddSeconds(50)), MapEventDisabledMethods);
            Assert.Equal(
                PlayerPartyInteractionOutcomeType.HostileDemandAccepted,
                Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        });
    }

    [Fact]
    public void PvpRules_EndMeetingAsLeft_WhenAPartyNoLongerResolves()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        MakePartiesHostile(initiatorPartyId, responderPartyId);

        WithPvpRules(blockLeave: true, responseTimerSeconds: 0, () =>
        {
            var handler = Server.Resolve<PlayerPartyInteractionHandler>();
            var start = DateTime.UtcNow;
            Server.Call(() => handler.UtcNow = () => start);

            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            Server.NetworkSentMessages.Clear();

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
                Assert.True(Server.ObjectManager.Remove(responderParty));
                handler.CheckPvpRules(start);
            });

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
            Assert.Equal(
                PlayerPartyInteractionOutcomeType.Left,
                Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        });
    }

    [Fact]
    public void HostileDemand_ResponderYields_DeclaresWarAndAutoSurrendersResponder()
    {
        var (client1, client2, _, responderHeroId, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var initiatorMobilePartyId = GetMobilePartyId(Server, initiatorPartyId);
        var responderMobilePartyId = GetMobilePartyId(Server, responderPartyId);
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);
        PreparePlayerPartyForCapture(responderHeroId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.HostileDemand);
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmHostileDemand);

        // BR-061 baseline: the responder's heroes and regular troops become the initiator's prisoners on
        // the yield, so snapshot the rosters first — harness parties spawn with their own rosters, and raw
        // hero roster elements are never transferred (each hero is captured individually via
        // TakePrisonerAction: the responder hero directly, every other rider — the harness lord party's
        // bootstrap lord included — through the companion capture).
        var responderTroopsAtSurrender = GetPartyNonHeroManCount(Server, responderMobilePartyId);
        var responderRidingHeroes = GetPartyLiveHeroCount(Server, responderMobilePartyId);
        var initiatorPrisonersBefore = GetPartyPrisonerCount(Server, initiatorMobilePartyId);
        var initiatorPrisonersBeforeByClient = Clients.ToDictionary(c => c, c => GetPartyPrisonerCount(c, initiatorMobilePartyId));

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.YieldHostileDemand, HostileDemandSurrenderDisabledMethods());

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.HostileDemandYielded, ended.OutcomeType);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());
        var closeEncounter = Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>().Single();
        Assert.Contains(initiatorPartyId, closeEncounter.PartyIds);
        Assert.Contains(responderPartyId, closeEncounter.PartyIds);

        var warDeclared = Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>().Single();
        Assert.Equal(initiatorClanId, warDeclared.Faction1Id);
        Assert.Equal(responderClanId, warDeclared.Faction2Id);

        AssertWarDeclared(Server, initiatorClanId, responderClanId);
        AssertCaptivity(Server, responderHeroId, initiatorMobilePartyId);
        // BR-061: the yielded party's heroes AND regular troops are all recorded as the initiator's prisoners.
        AssertPartyPrisonerCount(Server, initiatorMobilePartyId, initiatorPrisonersBefore + responderTroopsAtSurrender + responderRidingHeroes);
        AssertPartyManCount(Server, responderMobilePartyId, 0);
        AssertHostileEncounterTornDown(Server, initiatorPartyId);
        AssertCapturedPlayerPartyParked(Server, responderPartyId);
        var leaderChanged = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkChangePartyLeader>());
        Assert.Equal(responderMobilePartyId, leaderChanged.MobilePartyId);
        Assert.Null(leaderChanged.LeaderHeroId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyComponentLeaderChanged>());

        // The troop transfer replicates as coalesced roster deltas; drain them before reading client state.
        TestEnvironment.FlushCoalescer();

        foreach (var syncedClient in Clients)
        {
            Assert.Contains(syncedClient.InternalMessages.GetMessages<DeclareWarChanged>(), message =>
                message.Faction1Id == initiatorClanId &&
                message.Faction2Id == responderClanId);
            AssertWarDeclared(syncedClient, initiatorClanId, responderClanId);
            AssertCaptivity(syncedClient, responderHeroId, initiatorMobilePartyId);
            AssertPartyPrisonerCount(syncedClient, initiatorMobilePartyId,
                initiatorPrisonersBeforeByClient[syncedClient] + responderTroopsAtSurrender + responderRidingHeroes);
            AssertPartyManCount(syncedClient, responderMobilePartyId, 0);
            AssertHostileEncounterTornDown(syncedClient, initiatorPartyId);
            AssertCapturedPlayerPartyParked(syncedClient, responderPartyId);
        }
    }

#if DEBUG
    // The ally join start_naval uses: a close from an earlier battle names that battle and must not close the join
    // into a later one, while a close naming this battle, or no battle, still does. No player interaction precedes the
    // join to clear the close.
    [Theory]
    [InlineData(false, "earlier", true)]
    [InlineData(true, "earlier", true)]
    [InlineData(false, "this", false)]
    [InlineData(true, "this", false)]
    [InlineData(false, "none", false)]
    [InlineData(true, "none", false)]
    public void AllyJoinEncounter_OpensUnlessTheCloseBeforeItCoveredThisBattle(bool naval, string closedBattle, bool expectOpened)
    {
        var (_, client2, _, allyPartyId) = CreateTwoPlayerParties();
        var battle = CreateServerMapEvent();
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent));
                mapEvent.Position = new CampaignVec2(default, isOnLand: !naval);
            });
        }

        SetMainParty(client2, allyPartyId);
        var closedMapEventId = closedBattle switch
        {
            "earlier" => "MapEvent_EarlierBattle",
            "this" => battle.MapEventId,
            _ => null,
        };
        client2.SimulateMessage(this, new NetworkClosePvpEncounter(new[] { allyPartyId }, null, closedMapEventId));

        string? enemyPartyId = null;
        Server.Call(() =>
        {
            var objectManager = Server.ObjectManager;
            Assert.True(objectManager.TryGetObject<MobileParty>(battle.AttackerPartyId, out var enemyParty));
            Assert.True(objectManager.TryGetObject<MobileParty>(battle.DefenderPartyId, out var defenderParty));
            Assert.True(objectManager.TryGetObject<PartyBase>(allyPartyId, out var allyParty));
            Assert.True(objectManager.TryGetId(enemyParty.Party, out enemyPartyId));
            Assert.True(Server.Resolve<GameInterface.Services.MapEvents.NavalScenarios.INavalBattleStaging>().TryJoinNavalAlly(
                battle.MapEventId, enemyParty, defenderParty, allyParty.MobileParty, out var error), error);
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat))).ToList());

        if (expectOpened)
        {
            AssertHostileEncounterMapEvent(client2, battle.MapEventId, enemyPartyId!, allyPartyId);
            return;
        }

        client2.Call(() => Assert.Null(PlayerEncounter.Current), MapEventDisabledMethods);
    }
#endif

    [Fact]
    public void HostilePlayerParties_RequestStartsDialogWithOfferServicesDisabledAndTradeAvailable()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        MakePartiesHostile(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionDenied>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());

        var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single();
        Assert.Equal(initiatorPartyId, started.InitiatorPartyId);
        Assert.Equal(responderPartyId, started.ResponderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == started.SessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.True(initialState.IsHostile);
        Assert.Contains(PlayerPartyInteractionOption.TradeProposal, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.TradeProposal, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.OfferServices, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.HostileDemand, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.HostileDemand, initialState.EnabledOptions);

        client1.Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(initialState);
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.OfferServices, out var explanation));
            Assert.Equal("Not available while hostile", explanation.ToString());
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.TradeProposal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.HostileDemand));
        });

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        OpenServiceOptions(client1, initialState);
        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());

        SubmitDialogOption(client1, initialState, PlayerPartyInteractionOption.TradeProposal);

        var proposalStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(proposalStates, s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForResponse &&
            s.Proposal == PlayerPartyInteractionProposal.Trade);
        Assert.Contains(proposalStates, s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.Trade &&
            s.Options.Contains(PlayerPartyInteractionOption.AcceptProposal));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());

        SubmitOption(client2, started.SessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        Assert.Contains(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(), s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.TradeActive);
    }

    [Fact]
    public void AiPartyConversation_UsesExistingAllowPath()
    {
        var (client1, _, initiatorPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();

        RequestInteraction(client1, initiatorPartyId, aiPartyId);

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(initiatorPartyId, allowed.AttackerId);
        Assert.Equal(aiPartyId, allowed.DefenderId);
        Assert.Equal("e2e-conversation-request", allowed.RequestId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        AssertInteractionStateCleared(client1);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(
            new NetworkConversationEnded("e2e-conversation-request")));
    }

    [Fact]
    public void AiPartyConversation_AllowedThreadFinish_ReleasesServerEngagement()
    {
        var (client1, _, initiatorPartyId, _) = CreateTwoPlayerParties();
        var firstAiPartyId = CreateMobilePartyBase();
        var secondAiPartyId = CreateMobilePartyBase();

        SetMainParty(client1, initiatorPartyId);
        EnableHeadlessEncounterFinish(client1);
        SetMockPlayerEncounter(client1);
        client1.NetworkSentMessages.Clear();

        var disabledRouter = new[] { GetNetworkRoutingMethod() };
        PublishConversationRequest(client1, initiatorPartyId, firstAiPartyId, disabledRouter);
        var request = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryBeginEngagement(
                client1.NetPeer,
                initiatorPartyId,
                firstAiPartyId,
                wasAiDisabled: false,
                requestId: request.RequestId));
        });
        client1.NetworkSentMessages.Clear();

        client1.Call(() =>
        {
            using (new AllowedThread())
            {
                PlayerEncounter.Finish(false);
            }
        }, MapEventDisabledMethods);

        var ended = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(request.RequestId, ended.RequestId);
        AssertHasPlayerEncounter(client1, expected: false);
        Server.Call(() =>
            Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client1.NetPeer, out _)));

        Server.NetworkSentMessages.Clear();
        RequestInteraction(client1, initiatorPartyId, secondAiPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
    }

    [Fact]
    public void PendingReplacementRejected_WhenActiveEncounterFinishes_ReleasesActiveEngagement()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var activeAiPartyId = CreateMobilePartyBase();
        var replacementAiPartyId = CreateMobilePartyBase();

        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);
        SetMockPlayerEncounter(client);
        var activeRequestId = CaptureConversationRestart(client);

        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryBeginEngagement(
                client.NetPeer,
                playerPartyId,
                activeAiPartyId,
                wasAiDisabled: false,
                requestId: activeRequestId));
        });
        DeliverConversationApproval(
            client,
            playerPartyId,
            activeAiPartyId,
            activeRequestId,
            ConversationRestartSource.PlayerEncounter,
            forcePlayerOutFromSettlement: false);

        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        // Let the server reject the replacement while its reply remains in flight.
        PublishConversationRequest(
            client,
            playerPartyId,
            replacementAiPartyId,
            new[] { GetDirectNetworkRoutingMethod() });

        var replacementRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        using (new ReliableMessageDeliveryBlocker<NetworkConversationDenied>())
            Server.SimulateMessage(client.NetPeer, replacementRequest);
        var denial = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Assert.Equal(replacementRequest.RequestId, denial.RequestId);
        Assert.Equal(ConversationDeniedReason.PartyEngaged, denial.Reason);
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(activeRequestId, engagement.RequestId);
        });

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            using (new AllowedThread())
            {
                PlayerEncounter.Finish(false);
            }
        }, MapEventDisabledMethods);

        var endedRequestIds = client.NetworkSentMessages
            .GetMessages<NetworkConversationEnded>()
            .Select(message => message.RequestId)
            .ToArray();
        Assert.Equal(2, endedRequestIds.Length);
        Assert.Contains(replacementRequest.RequestId, endedRequestIds);
        Assert.Contains(activeRequestId, endedRequestIds);
        AssertHasPlayerEncounter(client, expected: false);
        Server.Call(() =>
            Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _)));

        Server.NetworkSentMessages.Clear();
        RequestInteraction(client, playerPartyId, replacementAiPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
    }

    // Issue #3056: a captive's client never finishes its encounter, so the capture must free the captor.
    [Fact]
    public void CapturedByHeldParty_OtherPlayerRequest_IsAllowed()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (_, captorMobilePartyId, captorPartyId) = CreateAiPartyWithRegisteredLeader();
        PreparePlayerPartyForCapture(parties.InitiatorHeroId, parties.InitiatorPartyId);

        Server.Call(() =>
            Assert.True(Server.Resolve<ConversationPartyTracker>().TryBeginEngagement(
                parties.Client1.NetPeer,
                parties.InitiatorPartyId,
                captorPartyId,
                wasAiDisabled: false,
                requestId: "e2e-conversation-request")));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(parties.InitiatorHeroId, out var captive));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(captorMobilePartyId, out var captor));
            TakePrisonerAction.Apply(captor.Party, captive);
        }, MapEventDisabledMethods);
        AssertCaptivity(Server, parties.InitiatorHeroId, captorMobilePartyId);

        Server.NetworkSentMessages.Clear();
        RequestInteraction(parties.Client2, parties.ResponderPartyId, captorPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        var allowed = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Equal(parties.ResponderPartyId, allowed.AttackerId);
        Assert.Equal(captorPartyId, allowed.DefenderId);
    }

    [Fact]
    public async System.Threading.Tasks.Task ConversationDenial_QueuedBeforeRetry_DoesNotClearNewPendingRequest()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var firstAiPartyId = CreateMobilePartyBase();
        var secondAiPartyId = CreateMobilePartyBase();
        var disabledRouter = new[] { GetNetworkRoutingMethod() };

        SetMockPlayerEncounter(client);
        PublishConversationRequest(client, playerPartyId, firstAiPartyId, disabledRouter);
        var firstRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        ResetConversationRequestCooldown(client);

        await System.Threading.Tasks.Task.Run(() =>
            client.SimulateMessage(
                Server.NetPeer,
                new NetworkConversationDenied(
                    ConversationDeniedReason.PartyEngaged,
                    firstRequest.RequestId),
                markGameThread: false));
        Common.GameThread.Instance.MarkGameThread();

        Assert.Equal(firstRequest.RequestId, GetPendingConversationRequestId(client));

        client.NetworkSentMessages.Clear();
        PublishConversationRequest(client, playerPartyId, secondAiPartyId, disabledRouter);
        var secondRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());

        client.Call(() => Common.GameThread.Instance.Update(TimeSpan.Zero));

        Assert.Equal(secondRequest.RequestId, GetPendingConversationRequestId(client));

        client.NetworkSentMessages.Clear();
        client.Call(() =>
            client.Resolve<IMessageBroker>().Publish(this, new ConversationEnded()));

        var ended = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(secondRequest.RequestId, ended.RequestId);
    }

    [Fact]
    public void ConversationDenial_WithoutRequestId_ShowsNoMessage()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        var lastMessageField = AccessTools.Field(typeof(ConversationPartyHold), "lastInteractionBlockedMessageUtc");
        Assert.NotNull(lastMessageField);

        SetMockPlayerEncounter(client);
        PublishConversationRequest(client, playerPartyId, aiPartyId, new[] { GetNetworkRoutingMethod() });
        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        lastMessageField.SetValue(null, DateTime.MinValue);

        try
        {
            client.SimulateMessage(Server.NetPeer, new NetworkConversationDenied(ConversationDeniedReason.PartyEngaged, null));

            Assert.Equal(DateTime.MinValue, (DateTime)lastMessageField.GetValue(null)!);
            Assert.Equal(request.RequestId, GetPendingConversationRequestId(client));

            client.SimulateMessage(Server.NetPeer, new NetworkConversationDenied(ConversationDeniedReason.PartyEngaged, request.RequestId));

            Assert.NotEqual(DateTime.MinValue, (DateTime)lastMessageField.GetValue(null)!);
            Assert.Null(GetPendingConversationRequestId(client));
        }
        finally
        {
            lastMessageField.SetValue(null, DateTime.MinValue);
        }
    }

    [Fact]
    public void ConversationApproval_ReplacesCapturedEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();

        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);
        var capturedEncounter = SetMockPlayerEncounter(client);
        var requestId = CaptureConversationRestart(client);

        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            requestId,
            ConversationRestartSource.PlayerEncounter,
            forcePlayerOutFromSettlement: true);

        client.Call(() =>
        {
            Assert.NotSame(capturedEncounter, PlayerEncounter.Current);
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(aiPartyId, out var aiParty));
            Assert.Same(aiParty, PlayerEncounter.EncounteredParty);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public async System.Threading.Tasks.Task ConversationApproval_PumpedNewerApproval_KeepsNewerRequestActive()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (_, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var aiMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var aiPartyId = GetPartyBaseId(Server, aiMobilePartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);
        SetMockPlayerEncounter(client);

        var firstRequestId = CaptureConversationRestart(client);
        var secondRequestId = CaptureConversationRestart(client);
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryBeginEngagement(
                client.NetPeer,
                playerPartyId,
                aiPartyId,
                wasAiDisabled: false,
                requestId: firstRequestId));
            Assert.True(tracker.TryBeginEngagement(
                client.NetPeer,
                playerPartyId,
                aiPartyId,
                wasAiDisabled: false,
                requestId: secondRequestId));
        });

        await System.Threading.Tasks.Task.Run(() =>
            client.SimulateMessage(
                Server.NetPeer,
                new NetworkAllowConversation(
                    aiPartyId,
                    playerPartyId,
                    forcePlayerOutFromSettlement: false,
                    ConversationRestartSource.EncounterManager,
                    secondRequestId),
                markGameThread: false));
        Common.GameThread.Instance.MarkGameThread();
        Assert.True(client.PendingGameThreadActionCount > 0);

        var getEncounterMenu = AccessTools.Method(
            typeof(DefaultEncounterGameMenuModel),
            nameof(DefaultEncounterGameMenuModel.GetEncounterMenu));
        Assert.NotNull(getEncounterMenu);
        var harmony = new Harmony($"{nameof(PlayerPartyInteractionFlowTests)}.approval-pump");
        var startBattleInternal = AccessTools.Method(typeof(PlayerEncounter), "StartBattleInternal");
        Assert.NotNull(startBattleInternal);
        harmony.Patch(
            getEncounterMenu,
            prefix: new HarmonyMethod(
                typeof(PlayerPartyInteractionFlowTests),
                nameof(ForceImmediateBattleEncounterMenu)));
        harmony.Patch(
            startBattleInternal,
            postfix: new HarmonyMethod(
                typeof(PlayerPartyInteractionFlowTests),
                nameof(PublishConversationEnded)));

        client.NetworkSentMessages.Clear();

        try
        {
            DeliverConversationApproval(
                client,
                playerPartyId,
                aiPartyId,
                firstRequestId,
                ConversationRestartSource.EncounterManager,
                forcePlayerOutFromSettlement: false,
                AccessTools.Method(
                    typeof(GameMenu),
                    nameof(GameMenu.ActivateGameMenu),
                    new[] { typeof(string) }));
        }
        finally
        {
            harmony.Unpatch(getEncounterMenu, HarmonyPatchType.Prefix, harmony.Id);
            harmony.Unpatch(startBattleInternal, HarmonyPatchType.Postfix, harmony.Id);
        }

        var endedDuringRestart = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(firstRequestId, endedDuringRestart.RequestId);
        Assert.Equal(secondRequestId, GetActiveConversationRequestId(client));
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(secondRequestId, engagement.RequestId);
        });

        client.NetworkSentMessages.Clear();
        client.Call(() =>
            client.Resolve<IMessageBroker>().Publish(this, new ConversationEnded()));

        var ended = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(secondRequestId, ended.RequestId);
        Server.Call(() =>
            Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _)));
    }

    [Fact]
    public void ApprovedRestart_StartBattleInternal_UsesRegisteredServerMapEventForAttack()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (_, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var opponentMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var opponentPartyId = GetPartyBaseId(Server, opponentMobilePartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        SetMainParty(client, playerPartyId);

        string? mapEventId = null;
        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<PartyBase>(opponentPartyId, out var opponentParty));

                var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
                encounter._attackerParty = playerParty;
                encounter._defenderParty = opponentParty;
                Campaign.Current.PlayerEncounter = encounter;

                MapEvent? mapEvent;
                using (new AllowedThread())
                {
                    mapEvent = InvokePatchedStartBattleInternal(encounter);
                }

                Assert.NotNull(mapEvent);
                Assert.Same(mapEvent, encounter._mapEvent);
                Assert.Same(mapEvent, playerParty.MapEvent);
                Assert.Same(mapEvent, opponentParty.MapEvent);
                Assert.Contains(mapEvent, Campaign.Current.MapEventManager.MapEvents);
                Assert.True(client.ObjectManager.TryGetId(mapEvent, out mapEventId));
            }, MapEventDisabledMethods);

            Assert.NotNull(mapEventId);
            Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimSimulation(mapEventId!)));
            client.NetworkSentMessages.Clear();
            Server.NetworkSentMessages.Clear();

            client.Call(() =>
            {
                var battleStartCoordinator = UseBattleStartCoordinatorOf(client);
                Assert.Same(battleStartCoordinator, BattleStartCoordinator.Instance);
                InvokePatchedEncounterAttack();
                Assert.Same(battleStartCoordinator, BattleStartCoordinator.Instance);
            }, MapEventDisabledMethods);

            var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleStartRequest>());
            Assert.Equal((int)BattleStartMode.Mission, request.Mode);
            Assert.Equal(mapEventId, request.MapEventId);
            Assert.Equal(playerMobilePartyId, request.AttackerPartyId);
            Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        }
        finally
        {
            if (mapEventId != null)
                Server.Call(() => ServerBattleModeArbiter.Release(mapEventId));
        }
    }

    [Fact]
    public void DuplicateConversationApproval_DoesNotReplaceOpenEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();

        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);
        SetMockPlayerEncounter(client);
        var requestId = CaptureConversationRestart(client);
        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            requestId,
            ConversationRestartSource.PlayerEncounter,
            forcePlayerOutFromSettlement: false);

        PlayerEncounter? openedEncounter = null;
        client.Call(() => openedEncounter = PlayerEncounter.Current);
        client.NetworkSentMessages.Clear();

        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            requestId,
            ConversationRestartSource.PlayerEncounter,
            forcePlayerOutFromSettlement: false);

        client.Call(() => Assert.Same(openedEncounter, PlayerEncounter.Current));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
    }

    [Fact]
    public void ServerDetectedApproval_BehindInventoryScreen_OpensMeetingOnceMapIsActive()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        SetMainParty(client, playerPartyId);

        using var conversations = RecordMapConversationStarts();
        using var coveredMap = CoverMapWithInventory(client);
        client.NetworkSentMessages.Clear();

        // A party caught the player while the inventory is open, so the server approves without a request id.
        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            requestId: null!,
            ConversationRestartSource.EncounterManager,
            forcePlayerOutFromSettlement: false);

        // Co-op keeps ticking the campaign under the inventory.
        TickCampaign(client);

        AssertHasPlayerEncounter(client, expected: false);
        Assert.Equal(0, conversations.CountFor(client));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());

        CloseInventory(client);
        TickCampaign(client);

        AssertHasPlayerEncounter(client, expected: true);
        Assert.Equal(1, conversations.CountFor(client));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
    }

    [Fact]
    public void ApprovalAfterInventoryCloses_ReplacesWaitingApprovalAndReleasesOlder()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        SetMainParty(client, playerPartyId);

        var olderRequestId = CaptureConversationRestart(client);
        var newerRequestId = CaptureConversationRestart(client);
        using var conversations = RecordMapConversationStarts();
        using var coveredMap = CoverMapWithInventory(client);
        client.NetworkSentMessages.Clear();

        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            olderRequestId,
            ConversationRestartSource.EncounterManager,
            forcePlayerOutFromSettlement: false);

        // The game thread drains the retry's approval in the frame the inventory closes, before the campaign ticks.
        CloseInventory(client);
        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            newerRequestId,
            ConversationRestartSource.EncounterManager,
            forcePlayerOutFromSettlement: false);
        Assert.Equal(0, conversations.CountFor(client));

        TickCampaign(client);

        Assert.Equal(1, conversations.CountFor(client));
        Assert.Equal(newerRequestId, GetActiveConversationRequestId(client));
        var ended = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(olderRequestId, ended.RequestId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EncounterFinishWhileApprovalWaits_DropsApprovalAndReleasesItsHoldOnce(bool serverDetected)
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        SetMainParty(client, playerPartyId);

        var waitingRequestId = serverDetected ? null : CaptureConversationRestart(client);
        using var conversations = RecordMapConversationStarts();
        using var coveredMap = CoverMapWithInventory(client);
        client.NetworkSentMessages.Clear();

        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            waitingRequestId!,
            ConversationRestartSource.EncounterManager,
            forcePlayerOutFromSettlement: false);

        client.Call(() => client.Resolve<IMessageBroker>().Publish(this, new ConversationEnded()));

        // A server-detected approval's null id is the same one the null fallback releases.
        Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkConversationEnded>(),
            ended => ended.RequestId == waitingRequestId);

        CloseInventory(client);
        TickCampaign(client);

        AssertHasPlayerEncounter(client, expected: false);
        Assert.Equal(0, conversations.CountFor(client));
    }

    // The patched OpenMapConversation inlines SetupAndStartMapConversation, so a patch on it never runs and the
    // recorder sits on StartNew, its next call. Skipping it also keeps the dialog flow, which needs real agents, out.
    private static MethodCallRecorder RecordMapConversationStarts() => new(AccessTools.Method(
        typeof(ConversationManager), nameof(ConversationManager.StartNew)));

    // Opens the inventory over the client's map and adds the vanilla meeting menu an approved restart opens.
    // The static swap is the last step, so a failure before it leaves nothing to restore.
    private static CoveredMap CoverMapWithInventory(EnvironmentInstance client)
    {
        var previousStates = GameStateManager._current;
        client.Call(() =>
        {
            var states = Game.Current.GameStateManager;
            states._gameStates.Add(states.CreateState<MapState>());
            states._gameStates.Add(states.CreateState<InventoryState>());
            var behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>();
            new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager)
                .AddGameMenu("encounter_meeting", "{=!}.", behavior.game_menu_encounter_meeting_on_init);
            GameStateManager._current = states;
        });
        return new CoveredMap(client, previousStates);
    }

    // Clears the encounter the test opened and restores the static state manager, which E2E instances share.
    private sealed class CoveredMap : IDisposable
    {
        private readonly EnvironmentInstance client;
        private readonly GameStateManager previousStates;

        public CoveredMap(EnvironmentInstance client, GameStateManager previousStates)
        {
            this.client = client;
            this.previousStates = previousStates;
        }

        public void Dispose()
        {
            try
            {
                client.Call(() => Campaign.Current.PlayerEncounter = null);
            }
            finally
            {
                GameStateManager._current = previousStates;
            }
        }
    }

    private static void CloseInventory(EnvironmentInstance client) => client.Call(() =>
    {
        var states = GameStateManager.Current;
        states._gameStates.RemoveAt(states._gameStates.Count - 1);
        Assert.IsType<MapState>(states.ActiveState);
    });

    private void TickCampaign(EnvironmentInstance client) =>
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this, new CampaignTick()), MapEventDisabledMethods);

    [Fact]
    public void StaleConversationApproval_DoesNotReleaseNewerServerEngagement()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        var unrelatedPartyId = CreateMobilePartyBase();
        var capturedEncounter = SetMockPlayerEncounter(client);
        var staleRequestId = CaptureConversationRestart(client);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(unrelatedPartyId, out var unrelatedParty));
            capturedEncounter._encounteredParty = unrelatedParty;
        });
        var currentRequestId = CaptureConversationRestart(client);

        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryBeginEngagement(
                client.NetPeer,
                playerPartyId,
                aiPartyId,
                wasAiDisabled: false,
                requestId: currentRequestId));
        });

        client.NetworkSentMessages.Clear();
        DeliverConversationApproval(
            client,
            playerPartyId,
            aiPartyId,
            staleRequestId,
            ConversationRestartSource.PlayerEncounter,
            forcePlayerOutFromSettlement: false);

        client.Call(() => Assert.Same(capturedEncounter, PlayerEncounter.Current));
        var ended = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkConversationEnded>());
        Assert.Equal(staleRequestId, ended.RequestId);
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(currentRequestId, engagement.RequestId);
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(
            new NetworkConversationEnded(currentRequestId)));
    }

    [Fact]
    public void SallyOutConsequence_ApprovedWhileSiegeLeaderPending_OpensSiegeEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        var pendingMapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>(MapEventDisabledMethods);

        var capturedEncounter = PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId);
        client.NetworkSentMessages.Clear();

        var captureDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeSallyOutConsequence, captureDisabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Assert.Equal(playerPartyId, request.AttackerId);
        Assert.Equal(siege.LeaderPartyId, request.DefenderId);
        Assert.Equal(ConversationRestartSource.EncounterManager, request.Source);
        client.Call(() => Assert.Same(capturedEncounter, PlayerEncounter.Current));

        MarkPartyPending(client, pendingMapEventId, siege.LeaderPartyId);

        DeliverConversationApproval(
            client,
            request.AttackerId,
            request.DefenderId,
            request.RequestId,
            request.Source,
            request.ForcePlayerOutFromSettlement,
            AccessTools.Method(
                typeof(DefaultEncounterGameMenuModel),
                nameof(DefaultEncounterGameMenuModel.GetEncounterMenu)));

        AssertApprovedSiegeEncounter(
            client,
            capturedEncounter,
            siege.SettlementId,
            siege.LeaderPartyId);
    }

    [Fact]
    public void SallyOutConsequence_PlayerBesieger_BindsBesiegerWithoutRestartingLeadersEncounter()
    {
        var (client, besiegerClient, defenderPartyId, besiegerPartyId) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(besiegerClient, "PlayerTwo");
        SetMainParty(besiegerClient, besiegerPartyId);
        PrepareSiegeStrategiesMenu(besiegerClient);

        var siege = CreateSyncedSiege(GetMobilePartyId(Server, besiegerPartyId));
        PrepareBreakInDefenderEligibility(defenderPartyId, siege.SettlementId, besiegerPartyId);
        var approval = ApproveSallyOut(client, defenderPartyId, siege.SettlementId);
        using var encounterFinishes = new MethodCallRecorder(Priority.First, true,
            AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)));

        // Deliver outside the mock router's flush so the blocking battle start can pump the reply.
        DeliverConversationApproval(
            client,
            approval.AttackerId,
            approval.DefenderId,
            approval.RequestId,
            approval.Source,
            approval.ForcePlayerOutFromSettlement,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }));

        // The leader's only Finish comes from vanilla RestartPlayerEncounter. The attach callback runs while StartBattle
        // is still binding that encounter, so it must not finish it again.
        Assert.Equal(1, encounterFinishes.CountFor(client));
        var created = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Assert.Equal(MapEventCreationOutcome.Created, created.Outcome);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(created.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsSallyOut);
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Same(mapEvent, PlayerEncounter.Current!._mapEvent);
        });
        besiegerClient.Call(() =>
        {
            Assert.True(besiegerClient.ObjectManager.TryGetObject<MapEvent>(created.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsSallyOut);
            Assert.Same(mapEvent, MobileParty.MainParty.MapEvent);
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Same(mapEvent, PlayerEncounter.Current!._mapEvent);
            Assert.Equal("encounter", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
        });
    }

    [Fact]
    public void SallyOutConsequence_CampLeaderLeavesAfterApproval_RejectsBattleCreation()
    {
        var (client, besiegerClient, defenderPartyId, besiegerPartyId) = CreateTwoPlayerParties();
        var besiegerMobilePartyId = GetMobilePartyId(Server, besiegerPartyId);
        var siege = CreateSyncedSiege(besiegerMobilePartyId);
        PrepareBreakInDefenderEligibility(defenderPartyId, siege.SettlementId, besiegerPartyId);
        var remainingPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var approval = ApproveSallyOut(client, defenderPartyId, siege.SettlementId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(besiegerMobilePartyId, out var besieger));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(remainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(siege.SettlementId, out var settlement));
            // A second party keeps the siege alive and takes over as camp leader when the besieger breaks off.
            var camp = besieger.BesiegerCamp;
            remainingParty.ActualClan = besieger.ActualClan;
            remainingParty.LeaderHero._partyBelongedTo = remainingParty;
            remainingParty._besiegerCamp = camp;
            camp._besiegerParties.Add(remainingParty);
            EnsureEncounterModel();

            Server.SimulateMessage(besiegerClient.NetPeer, new NetworkRequestBreakSiege(besiegerMobilePartyId));

            Assert.Null(besieger.SiegeEvent);
            Assert.NotNull(settlement.SiegeEvent);
            Assert.Same(camp.SiegeEvent, settlement.SiegeEvent);
            Assert.Same(remainingParty, camp.LeaderParty);
        },
            // Break the siege on the server only so the defender's client still requests battle against the old camp leader.
            WithoutNetworkDelivery().Concat(SiegeCreationDisabledMethods)
                // Synthetic party visibility has no live campaign feat model.
                .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat))));

        // Deliver outside the mock router's flush so the blocking battle start can pump the reply.
        DeliverConversationApproval(
            client,
            approval.AttackerId,
            approval.DefenderId,
            approval.RequestId,
            approval.Source,
            approval.ForcePlayerOutFromSettlement,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }));

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(MapEventCreationOutcome.Rejected, reply.Outcome);

        client.PumpGameThread();
        client.Call(() => Assert.Null(PlayerEncounter.Current), MapEventDisabledMethods);
    }

    private NetworkAllowConversation ApproveSallyOut(EnvironmentInstance client, string defenderPartyId, string settlementId)
    {
        PrepareClientSiegeEncounter(client, defenderPartyId, settlementId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(defenderPartyId, out var defender));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            defender.MobileParty._currentSettlement = settlement;
        });

        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(InvokeSallyOutConsequence, WithoutNetworkDelivery());
        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), WithoutNetworkDelivery());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
    }

    [Fact]
    public void BreakInContinuation_ServerEntryPrecedesApprovalAndOpensPendingSiegeEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var playerMobilePartyId = GetMobilePartyId(Server, playerPartyId);
        var siege = CreateSyncedSiege();
        var pendingMapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>(MapEventDisabledMethods);
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);

        var capturedEncounter = PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        AddRegularTroops(playerMobilePartyId, 200);
        Server.Call(() => Campaign.Current.Models.TroopSacrificeModel = new FixedTroopSacrificeModel(40));
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.Zero);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var breakInRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.Equal(playerMobilePartyId, breakInRequest.PartyId);
        Assert.Equal(siege.SettlementId, breakInRequest.SettlementId);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyOutsideSettlement(Server, playerMobilePartyId);
        foreach (var syncedClient in Clients)
            AssertPartyOutsideSettlement(syncedClient, playerMobilePartyId);
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
            Assert.Same(settlement, stagedLocationEncounter!.Settlement);
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                "stale-break-in-request",
                siege.SettlementId,
                approved: true));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyOutsideSettlement(client, playerMobilePartyId);
        client.Call(() => Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter));

        client.NetworkSentMessages.Clear();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var firstRequestId = breakInRequest.RequestId;
        breakInRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.NotEqual(firstRequestId, breakInRequest.RequestId);
        client.Call(() =>
        {
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
        });

        using (new ReliableMessageDeliveryBlocker<NetworkBreakInContinuationApproved>())
        {
            Server.Call(
                () =>
                {
                    Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                        playerMobilePartyId,
                        out var playerParty));
                    Assert.True(Server.ObjectManager.TryGetObject<Settlement>(
                        siege.SettlementId,
                        out var settlement));
                    Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(
                        siege.LeaderPartyId,
                        out var siegeLeaderParty));

                    VillageHostileFactionStanceHelper.ApplyWarStance(
                        siegeLeaderParty.MapFaction,
                        playerParty.MapFaction);
                    Assert.True(playerParty.IsActive);
                    Assert.Null(playerParty.CurrentSettlement);
                    Assert.Null(playerParty.BesiegerCamp);
                    Assert.Null(playerParty.Party.MapEventSide);
                    Assert.NotNull(settlement.SiegeEvent);
                    Assert.True(settlement.SiegeEvent.CanPartyJoinSide(
                        playerParty.Party,
                        BattleSideEnum.Defender));

                    PayBreakIn(client, playerParty, settlement);
                    Server.SimulateMessage(client.NetPeer, breakInRequest);
                },
                MapEventDisabledMethods);
        }

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBreakInResult>()).Approved);
        var settlementEntry = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkPartyEnterSettlement>());
        Assert.Equal(
            Server.GetHandle<MobileParty>(playerMobilePartyId),
            settlementEntry.PartyId);
        Assert.Equal(
            Server.GetHandle<Settlement>(siege.SettlementId),
            settlementEntry.SettlementId);
        var breakInApproval = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkBreakInContinuationApproved>());
        Assert.Equal(breakInRequest.RequestId, breakInApproval.RequestId);
        Assert.True(breakInApproval.Approved);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyEnteredSettlement(Server, playerMobilePartyId, siege.SettlementId);
        foreach (var syncedClient in Clients)
            AssertPartyEnteredSettlement(syncedClient, playerMobilePartyId, siege.SettlementId);
        client.Call(() =>
        {
            Assert.Same(capturedEncounter, PlayerEncounter.Current);
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            Assert.NotNull(Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>());
        });

        client.NetworkSentMessages.Clear();

        var captureContinuationDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .Append(AccessTools.Method(typeof(PlayerSiege), nameof(PlayerSiege.StartSiegePreparation)))
            .ToList();
        client.Call(
            () => client.SimulateMessage(Server.NetPeer, breakInApproval),
            captureContinuationDisabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Assert.Equal(siege.LeaderPartyId, request.AttackerId);
        Assert.Equal(playerPartyId, request.DefenderId);
        Assert.Equal(ConversationRestartSource.PlayerEncounter, request.Source);
        client.Call(() => Assert.Same(capturedEncounter, PlayerEncounter.Current));

        MarkPartyPending(client, pendingMapEventId, siege.LeaderPartyId);

        DeliverConversationApproval(
            client,
            request.AttackerId,
            request.DefenderId,
            request.RequestId,
            request.Source,
            request.ForcePlayerOutFromSettlement);

        AssertApprovedSiegeEncounter(
            client,
            capturedEncounter,
            siege.SettlementId,
            siege.LeaderPartyId);
    }

    [Fact]
    public void BreakInContinuation_PendingRequestSuppressesDuplicateAttempt()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.FromMinutes(1));
        client.NetworkSentMessages.Clear();

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var request = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() => stagedLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(stagedLocationEncounter);

        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var retainedRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.Equal(request.RequestId, retainedRequest.RequestId);
        client.Call(() => Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter));
    }

    [Fact]
    public void BreakInContinuation_TimedOutRequestRetriesAndIgnoresStaleApproval()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(siege.LeaderPartyId, out var siegeLeaderParty));
                Assert.NotNull(playerParty.MobileParty);
                Assert.NotNull(siegeLeaderParty.MobileParty);

                using (new AllowedThread())
                {
                    playerParty.MobileParty.SetMoveEngageParty(
                        siegeLeaderParty.MobileParty,
                        MobileParty.NavigationType.Default);
                }

                Assert.Equal(AiBehavior.EngageParty, playerParty.MobileParty.DefaultBehavior);
            }, MapEventDisabledMethods);
        }
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.Zero);
        client.NetworkSentMessages.Clear();
        LocationEncounter? previousLocationEncounter = null;
        client.Call(() => previousLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.Null(previousLocationEncounter);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var firstRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? firstStagedLocationEncounter = null;
        client.Call(() => firstStagedLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(firstStagedLocationEncounter);

        client.NetworkSentMessages.Clear();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var replacementRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.NotEqual(firstRequest.RequestId, replacementRequest.RequestId);
        LocationEncounter? replacementLocationEncounter = null;
        client.Call(() => replacementLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(replacementLocationEncounter);

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                firstRequest.RequestId,
                firstRequest.SettlementId,
                approved: false));
        client.Call(() => Assert.Same(replacementLocationEncounter, PlayerEncounter.LocationEncounter));

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                replacementRequest.RequestId,
                replacementRequest.SettlementId,
                approved: false));
        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(PlayerEncounter.LocationEncounter);
        });
        TestEnvironment.FlushCoalescer();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.NotNull(playerParty.MobileParty);
                Assert.Equal(AiBehavior.Hold, playerParty.MobileParty.DefaultBehavior);
                Assert.Null(playerParty.MobileParty.TargetParty);
            });
        }
    }

    [Fact]
    public void BreakInContinuation_HandlerDisposedBeforeApproval_RestoresLocationEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.NetworkSentMessages.Clear();
        LocationEncounter? previousLocationEncounter = null;
        client.Call(() => previousLocationEncounter = PlayerEncounter.LocationEncounter);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        client.Call(() =>
        {
            Assert.NotSame(previousLocationEncounter, PlayerEncounter.LocationEncounter);
            client.Resolve<ClientSiegeEntryHandler>().Dispose();
            Assert.Same(previousLocationEncounter, PlayerEncounter.LocationEncounter);
        });
    }

    [Fact]
    public void BreakInContinuation_ApprovedAfterEncounterChanges_PreservesEnteredLocation()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var playerMobilePartyId = GetMobilePartyId(Server, playerPartyId);
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.NetworkSentMessages.Clear();

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var request = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() =>
        {
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkPartyEnterSettlement(
                client.GetHandle<Settlement>(siege.SettlementId),
                client.GetHandle<MobileParty>(playerMobilePartyId)));
        AssertPartyEnteredSettlement(client, playerMobilePartyId, siege.SettlementId);

        PlayerEncounter? changedEncounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            changedEncounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            changedEncounter.EncounterSettlementAux = settlement;
            Campaign.Current.PlayerEncounter = changedEncounter;
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                request.RequestId,
                request.SettlementId,
                approved: true));

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyEnteredSettlement(client, playerMobilePartyId, siege.SettlementId);
        client.Call(() =>
        {
            Assert.Same(changedEncounter, PlayerEncounter.Current);
            Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter);
        });
    }

    [Fact]
    public void ServerAiPartyEncounter_StartsConversationForDefendingPlayer()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (_, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var aiPartyId = CreateMobilePartyBase();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(aiPartyId, out var aiParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));

            EncounterManager.StartPartyEncounter(aiParty, playerParty);

            Assert.Null(aiParty.MapEvent);
            Assert.Null(playerParty.MapEvent);
        });

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(aiPartyId, allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);
        Assert.Null(allowed.RequestId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
    }

    // Vanilla StartPartyEncounter is skipped for server detected encounters, so the server fires its OnPartyEncounter
    // once it approves, which is what interrupts a player who is attacked mid wreckage investigation
    [Fact]
    public void ServerAiPartyEncounter_FiresOnPartyEncounterOnceForTheApprovedConversation()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (_, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var firstAiPartyId = CreateMobilePartyBase();
        var secondAiPartyId = CreateMobilePartyBase();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        var harmony = new Harmony($"e2e.ai-party-encounter.{Guid.NewGuid():N}");
        harmony.Patch(
            AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnPartyEncounter)),
            prefix: new HarmonyMethod(typeof(PlayerPartyInteractionFlowTests), nameof(RecordPartyEncounter)));
        recordedPartyEncounters = new List<(PartyBase, PartyBase)>();

        try
        {
            StartServerAiPartyEncounter(firstAiPartyId, playerPartyId);

            var (attacker, defender) = Assert.Single(recordedPartyEncounters);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(firstAiPartyId, out var aiParty));
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.Same(aiParty, attacker);
                Assert.Same(playerParty, defender);
            });

            // The second attacker's retries wait while the first conversation is open, so they fire nothing
            StartServerAiPartyEncounter(secondAiPartyId, playerPartyId);
            StartServerAiPartyEncounter(secondAiPartyId, playerPartyId);

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Where(allowed => allowed.AttackerId == secondAiPartyId));
            Assert.Single(recordedPartyEncounters);

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
            Server.PumpGameThread();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            recordedPartyEncounters = null;
        }
    }

    // The interaction session replaces vanilla StartPartyEncounter, so the server fires OnPartyEncounter for the
    // defending player, which is what interrupts their wreckage investigation
    [Fact]
    public void PvpInteractionRequest_FiresOnPartyEncounterOnceWithTheDefendingPlayer()
    {
        var (client1, _, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var harmony = new Harmony($"e2e.pvp-party-encounter.{Guid.NewGuid():N}");
        harmony.Patch(
            AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnPartyEncounter)),
            prefix: new HarmonyMethod(typeof(PlayerPartyInteractionFlowTests), nameof(RecordPartyEncounter)));
        recordedPartyEncounters = new List<(PartyBase, PartyBase)>();

        try
        {
            RequestInteraction(client1, initiatorPartyId, responderPartyId);

            var (attacker, defender) = Assert.Single(recordedPartyEncounters);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
                Assert.Same(initiatorParty, attacker);
                Assert.Same(responderParty, defender);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            recordedPartyEncounters = null;
        }
    }

    [Fact]
    public void ServerAiPartyEncounter_WhilePlayerTalksToAnotherParty_WaitsWithoutDenial()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (_, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var firstAiPartyId = CreateMobilePartyBase();
        var secondAiPartyId = CreateMobilePartyBase();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        StartServerAiPartyEncounter(firstAiPartyId, playerPartyId);
        Assert.Equal(firstAiPartyId, Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single().AttackerId);
        Server.NetworkSentMessages.Clear();

        // The second attacker retries on every tick while the first conversation is open.
        StartServerAiPartyEncounter(secondAiPartyId, playerPartyId);
        StartServerAiPartyEncounter(secondAiPartyId, playerPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(firstAiPartyId, engagement.PartyId);
            Assert.False(tracker.TryGetEngagement(secondAiPartyId, out _));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
        StartServerAiPartyEncounter(secondAiPartyId, playerPartyId);

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(secondAiPartyId, allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
    }

    [Fact]
    public void ServerAiPartyEncounter_WhilePlayerRequestedConversationIsOpen_Waits()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var requestedAiPartyId = CreateMobilePartyBase();
        var attackerAiPartyId = CreateMobilePartyBase();

        // The first conversation comes from the player's own request, which carries an id.
        SetMockPlayerEncounter(client);
        PublishConversationRequest(client, playerPartyId, requestedAiPartyId, new[] { GetDirectNetworkRoutingMethod() });
        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Assert.NotNull(request.RequestId);
        using (new ReliableMessageDeliveryBlocker<NetworkAllowConversation>())
            Server.SimulateMessage(client.NetPeer, request);
        Assert.Equal(request.RequestId, Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single().RequestId);
        Server.NetworkSentMessages.Clear();

        StartServerAiPartyEncounter(attackerAiPartyId, playerPartyId);
        StartServerAiPartyEncounter(attackerAiPartyId, playerPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(requestedAiPartyId, engagement.PartyId);
            Assert.Equal(request.RequestId, engagement.RequestId);
            Assert.False(tracker.TryGetEngagement(attackerAiPartyId, out _));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded(request.RequestId)));
        Server.PumpGameThread();
        StartServerAiPartyEncounter(attackerAiPartyId, playerPartyId);

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(attackerAiPartyId, allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
    }

    [Fact]
    public void ServerAiPartyEncounter_WithAttackerHeldByAnotherPlayer_DoesNotDeny()
    {
        var (client1, client2, firstPlayerPartyId, secondPlayerPartyId) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();

        StartServerAiPartyEncounter(aiPartyId, secondPlayerPartyId);
        Assert.Equal(secondPlayerPartyId, Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single().DefenderId);
        Server.NetworkSentMessages.Clear();

        StartServerAiPartyEncounter(aiPartyId, firstPlayerPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Server.Call(() =>
        {
            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(aiPartyId, out var engagement));
            Assert.Same(client2.NetPeer, engagement.EngagerKey);
            Assert.False(tracker.TryGetEngagement(client1.NetPeer, out _));
        });

        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
        StartServerAiPartyEncounter(aiPartyId, firstPlayerPartyId);

        Assert.Equal(firstPlayerPartyId, Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single().DefenderId);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
    }

    [Fact]
    public void ServerAiPartyEncounter_WhilePlayerInPlayerInteraction_Waits()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        Server.NetworkSentMessages.Clear();

        StartServerAiPartyEncounter(aiPartyId, initiatorPartyId);
        StartServerAiPartyEncounter(aiPartyId, responderPartyId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Server.Call(() => Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(aiPartyId, out _)));

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);
        Server.NetworkSentMessages.Clear();
        StartServerAiPartyEncounter(aiPartyId, initiatorPartyId);

        Assert.Equal(initiatorPartyId, Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single().DefenderId);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NpcPeaceBarter_ActiveHostileEncounter_AppliesPaymentPeaceAndHandlesConversationHold(
        bool serverHoldsConversation)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
            Assert.True(targetParty.IsActive);
            Assert.Equal(targetHero, targetParty.LeaderHero);
            if (serverHoldsConversation)
            {
                targetParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
                Assert.True(ConversationPartyHold.TryEngage(
                    Server.Resolve<ConversationPartyTracker>(),
                    client.NetPeer,
                    playerPartyId,
                    targetParty,
                    targetPartyId,
                    engagerIsDefender: true));
            }
            else
            {
                Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _));
            }
        });
        TestEnvironment.FlushCoalescer();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.MapParty,
            targetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "map-peace-success")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(targetPartyId, result.ContextId);
        Assert.Equal("map-peace-success", result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);

            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.False(tracker.TryGetEngagement(client.NetPeer, out _));
            Assert.False(targetParty.Ai.IsDisabled);
        });

        var peaceMade = Server.NetworkSentMessages.GetMessages<NetworkMakePeace>().Single();
        Assert.Equal(playerClanId, peaceMade.Faction1Id);
        Assert.Equal(targetClanId, peaceMade.Faction2Id);
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);

        Server.PumpGameThread();
    }

    /// <summary>
    /// Vanilla lists the lord's gold even when the lord has none, capped at 0, so clicking it offers
    /// 0 gold. That term moves nothing, so the peace offer is still sent without it and accepted.
    /// </summary>
    [Fact]
    public void NpcPeaceBarter_LordGoldOfferedAtZero_IsSentWithoutItAndAccepted()
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        MakePartiesHostile(playerPartyId, targetPartyId);
        var tracker = Server.Resolve<ConversationPartyTracker>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = 0;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, playerPartyId, targetParty, targetPartyId, engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

                var barter = new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);
                var peace = new PeaceBarterable(targetHero, playerHero.MapFaction, targetHero.MapFaction, CampaignTime.Years(1f));
                peace.SetIsOffered(true);
                barter.AddBarterable<OtherBarterGroup>(peace, isContextDependent: true);
                // CurrentAmount = 1 is what BarterItemVM sets on every listed barterable.
                var playerGold = new GoldBarterable(playerHero, targetHero, playerParty.Party, targetParty.Party, initialPlayerGold) { CurrentAmount = offeredGold };
                var lordGold = new GoldBarterable(targetHero, playerHero, targetParty.Party, playerParty.Party, 0) { CurrentAmount = 1 };
                Assert.Equal(0, lordGold.CurrentAmount);
                foreach (var gold in new[] { playerGold, lordGold })
                {
                    gold.SetIsOffered(true);
                    barter.AddBarterable<GoldBarterGroup>(gold);
                }

                BarterManager.Instance.ApplyAndFinalizePlayerBarter(playerHero, targetHero, barter);
            });
            TestEnvironment.FlushCoalescer();

            var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestPeaceBarter>());
            var term = Assert.Single(request.Terms);
            Assert.Equal((int)PeaceBarterTermType.Gold, term.Type);
            Assert.Equal(playerHeroId, term.OwnerHeroId);
            Assert.Equal(offeredGold, term.Amount);
            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        }
        finally
        {
            client.Call(PeaceBarterPatch.ClearPendingRequest);
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
        }

        Server.PumpGameThread();
    }

    /// <summary>Vanilla offers peace with no prisoner check on the party screen's Talk with a held lord (#4712).</summary>
    [Fact]
    public void NpcPeaceBarter_PrisonerHeldByPlayerParty_AppliesPaymentAndPeace()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            // A leaderless test party cannot be priced for peace.
            targetHero.PartyBelongedTo = null;
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
            Assert.Null(playerParty.CurrentSettlement);
            Assert.Null(targetHero.PartyBelongedTo);
        });

        TestEnvironment.FlushCoalescer();
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.PlayerPartyPrisoner,
            playerPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "prisoner-peace")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(playerPartyId, result.ContextId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
        });
        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NpcPeaceBarter_BesiegerOrDefender_EndsSiegeWithoutOpeningServerMenu(bool playerBesieges)
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (_, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);
        var siege = CreateSyncedSiege(playerBesieges ? playerMobilePartyId : targetMobilePartyId);
        var townId = TestEnvironment.CreateRegisteredObject<Town>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(siege.SettlementId, out var settlement));

            var playerParty = Server.GetRegisteredObject<MobileParty>(playerMobilePartyId);
            var ownerParty = playerBesieges ? targetParty : playerParty;
            SetupFief(settlement, Server.GetRegisteredObject<Town>(townId), ownerParty.Party);
            if (!playerBesieges)
            {
                // The player broke into the town before parleying with the besieger.
                playerParty._currentSettlement = settlement;
                settlement._partiesCache.Add(playerParty);
                targetParty.SetShortTermBehavior(AiBehavior.AssaultSettlement, settlement.Party);
            }

            // Enable vanilla's diplomacy teardown and map menu path in the test campaign.
            Campaign.Current.SiegeEventManager._siegeEvents.Add(settlement.SiegeEvent);
            Campaign.Current.Models.PartyImpairmentModel = new DefaultPartyImpairmentModel();
            Campaign.Current.Models.PartyNavigationModel = new DefaultPartyNavigationModel();
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            var states = Game.Current.GameStateManager;
            states._gameStates.Add(states.CreateState<MapState>());

            playerHero.Gold = initialPlayerGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                playerPartyId,
                targetParty,
                targetPartyId,
                engagerIsDefender: !playerBesieges));

            if (!playerBesieges)
            {
                // The queued assault must leave the defender's encounter open until submission.
                Assert.Equal(AiBehavior.AssaultSettlement, targetParty.ShortTermBehavior);
                Assert.False(InvokeEncounterPrefix("Prefix", targetParty, settlement));
                Assert.Null(targetParty.MapEvent);
                Assert.Null(settlement.Party.MapEvent);
            }
        });

        using var menus = new MethodCallRecorder(
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu)),
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.MapParty,
            targetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "besieger-peace-success")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("besieger-peace-success", result.RequestId);

        Server.PumpGameThread();
        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(siege.SettlementId, prompt.SettlementId);
        if (playerBesieges)
        {
            Server.Call(() => Assert.Null(Server.GetRegisteredObject<MobileParty>(playerMobilePartyId).BesiegerCamp));
            var left = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeLeftByDiplomacy>());
            Assert.Equal(playerMobilePartyId, left.PartyId);
            Assert.Equal(targetClanId, left.FactionId);
        }
        else
        {
            Assert.Equal(new[] { playerMobilePartyId }, prompt.DefenderPartyIds);
        }
        Assert.Empty(menus.CallsFor(Server));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void NpcPeaceBarter_StationarySettlementConversation_ReturnsAcceptedAfterMutation(
        bool failDuringPeaceDispatch,
        bool failAfterMutation)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;
        const string requestId = "settlement-peace-success";

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var harmony = new Harmony($"e2e.settlement-peace.{Guid.NewGuid():N}");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            playerParty.CurrentSettlement = settlement;
            targetHero.PartyBelongedTo = null;
            targetHero.StayingInSettlement = settlement;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.Equal(settlement, playerHero.CurrentSettlement);
            Assert.Equal(settlement, targetHero.CurrentSettlement);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });
        TestEnvironment.FlushCoalescer();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });

        if (failDuringPeaceDispatch)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnMakePeace)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyInteractionFlowTests),
                    nameof(ThrowDuringMakePeaceDispatch)));
        }
        else if (failAfterMutation)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnBarterAccepted)),
                postfix: new HarmonyMethod(
                    typeof(PlayerPartyInteractionFlowTests),
                    nameof(ThrowAfterBarterAccepted)));
        }

        try
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
                targetHeroId,
                PeaceConversationContext.Settlement,
                settlementId,
                new[]
                {
                    new PeaceBarterTerm(
                        PeaceBarterTermType.Gold,
                        playerHeroId,
                        objectId: null,
                        itemModifierId: null,
                        itemModifierNull: true,
                        amount: offeredGold),
                },
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(requestId, result.RequestId);
            var expectedPlayerGold = failDuringPeaceDispatch
                ? initialPlayerGold
                : initialPlayerGold - offeredGold;
            var expectedTargetGold = failDuringPeaceDispatch
                ? initialTargetGold
                : initialTargetGold + offeredGold;
            Assert.Equal(expectedPlayerGold, result.PlayerGold);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
                Assert.Equal(expectedPlayerGold, playerHero.Gold);
                Assert.Equal(expectedTargetGold, targetHero.Gold);
            });
            AssertPeaceMade(Server, playerClanId, targetClanId);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void NpcPeaceBarter_DifferentEngagedParty_RejectsWithoutEffects()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialRequestedTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (_, activeTargetMobilePartyId, activeTargetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (requestedTargetHeroId, requestedTargetMobilePartyId, requestedTargetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, _) = MakePartiesHostile(playerPartyId, activeTargetPartyId);
        var requestedTargetClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Clan>(playerClanId, out var playerClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(requestedTargetClanId, out var requestedTargetClan));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(requestedTargetHeroId, out var requestedTargetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(activeTargetMobilePartyId, out var activeTargetParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(requestedTargetMobilePartyId, out var requestedTargetParty));

            requestedTargetHero.Clan = requestedTargetClan;
            requestedTargetClan.SetLeader(requestedTargetHero);
            requestedTargetParty.ActualClan = requestedTargetClan;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerClan, requestedTargetClan);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, requestedTargetHero.MapFaction));

            playerHero.Gold = initialPlayerGold;
            requestedTargetHero.Gold = initialRequestedTargetGold;
            activeTargetParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(activeTargetParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(activeTargetPartyId, allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            requestedTargetHeroId,
            PeaceConversationContext.MapParty,
            requestedTargetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "map-peace-mismatch")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal(requestedTargetPartyId, result.ContextId);
        Assert.Equal("map-peace-mismatch", result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(requestedTargetHeroId, out var requestedTargetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(activeTargetMobilePartyId, out var activeTargetParty));
            Assert.Equal(initialPlayerGold, playerHero.Gold);
            Assert.Equal(initialRequestedTargetGold, requestedTargetHero.Gold);

            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(activeTargetPartyId, engagement.PartyId);
            Assert.True(activeTargetParty.Ai.IsDisabled);
        });
        AssertWarDeclared(Server, playerClanId, requestedTargetClanId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));

        Server.PumpGameThread();
    }

    [Fact]
    public void NpcPeaceBarter_ActiveLocationConversation_AppliesPaymentAndPeace()
    {
        const string locationId = "e2e_peace_location";
        const string requestId = "location-peace-success";
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
            Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
            Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                client.NetPeer,
                LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.Location,
            locationId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId)));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(locationId, result.ContextId);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryGetEngagement(client.NetPeer, out var npcKey));
            Assert.StartsWith(locationId + "|", npcKey);
        });

        var peaceMade = Server.NetworkSentMessages.GetMessages<NetworkMakePeace>().Single();
        Assert.Equal(playerClanId, peaceMade.Faction1Id);
        Assert.Equal(targetClanId, peaceMade.Faction2Id);
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);
        }

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkLocationConversationEnded()));

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NpcPeaceBarter_LordCapturedDuringConversation_RejectsStaleContext(bool inLocation)
    {
        const string locationId = "e2e_peace_location";
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        MakePartiesHostile(playerPartyId, targetPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var context = inLocation ? PeaceConversationContext.Location : PeaceConversationContext.Settlement;
        var contextId = inLocation ? locationId : settlementId;

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.Gold = 1_000_000;
            targetHero.PartyBelongedTo = null;
            playerParty.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);

            if (inLocation)
            {
                Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
                Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));
                Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                    client.NetPeer,
                    LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                    LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
            }

            // The request still identifies the conversation that was open before the lord was captured.
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
            Assert.True(targetHero.IsPrisoner);
            Assert.Equal(playerParty.Party, targetHero.PartyBelongedToAsPrisoner);
            Assert.Equal(settlement, targetHero.CurrentSettlement);
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            context,
            contextId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: 500_000),
            },
            requestId: "peace-before-capture")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.False(result.Accepted);
        Assert.Equal("That lord cannot negotiate this peace agreement.", result.Reason);
    }

    [Fact]
    public void NpcPeaceBarter_DifferentLocation_RejectsWithoutEffects()
    {
        const string activeLocationId = "e2e_active_peace_location";
        const string requestedLocationId = "e2e_wrong_peace_location";
        const string requestId = "location-peace-mismatch";
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
            Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                client.NetPeer,
                LocationConversationTracker.ComposeKey(activeLocationId, playerCharacterId),
                LocationConversationTracker.ComposeKey(activeLocationId, targetCharacterId)));
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.Location,
            requestedLocationId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId)));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal(requestedLocationId, result.ContextId);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialPlayerGold, playerHero.Gold);
            Assert.Equal(initialTargetGold, targetHero.Gold);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryGetEngagement(client.NetPeer, out var npcKey));
            Assert.StartsWith(activeLocationId + "|", npcKey);
        });
        AssertWarListsContainEachOther(Server, playerClanId, targetClanId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkLocationConversationEnded()));

        Server.PumpGameThread();
    }

    [Fact]
    public void BanditSafePassage_ActiveEncounter_AppliesPaymentAndSurvivesConversationRelease()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;
        const int offeredGold = 250;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();
        var joiningBanditMobilePartyId = CreateBanditParty("E2EBanditSafePassageJoiner");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(
                banditParty.MapFaction,
                playerParty.MapFaction);
            VillageHostileFactionStanceHelper.ApplyWarStance(
                joiningBanditParty.MapFaction,
                playerParty.MapFaction);
            Assert.True(joiningBanditParty.MapFaction.IsAtWarWith(playerParty.MapFaction));
            Assert.False(joiningBanditParty.MapFaction.IsAtWarWith(banditParty.MapFaction));
            joiningBanditParty.AttachedTo = banditParty;
            Assert.Same(banditParty, joiningBanditParty.AttachedTo);
            Assert.Contains(joiningBanditParty, banditParty.AttachedParties);
            banditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            joiningBanditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);

            Assert.False(banditParty.Ai.IsDisabled);
            EncounterManager.StartPartyEncounter(banditParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            offeredGold,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-payment")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(banditMobilePartyId, result.BanditPartyId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold - offeredGold, initialBanditGold + offeredGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold - offeredGold, initialBanditGold + offeredGold);

        Server.Call(() =>
        {
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;
            Assert.Equal(
                (int)BanditInteractionsCampaignBehavior.PlayerInteraction.PaidOffParty,
                interactions.PlayerInteractedBandits[playerHeroId][banditMobilePartyId]);

            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));
            Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes));
            Assert.True(disabledAttackTimes.ContainsKey(playerParty));
            Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                joiningBanditParty.Ai,
                out var joiningBanditDisabledAttackTimes));
            Assert.True(joiningBanditDisabledAttackTimes.ContainsKey(playerParty));
            Assert.Equal(AiBehavior.Hold, joiningBanditParty.DefaultBehavior);
            Assert.Null(joiningBanditParty.TargetParty);

            // HoursFromNow is stubbed to Zero by the E2E bootstrap; use a future deadline for the release assertion.
            DefaultMobilePartyAIModelPatches.PreventAttacksUntil(
                banditParty,
                playerParty,
                Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32));
            DefaultMobilePartyAIModelPatches.PreventAttacksUntil(
                joiningBanditParty,
                playerParty,
                Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));

                Assert.False(ConversationPartyHold.IsInPlayerConversation(banditParty));
                Assert.False(banditParty.Ai.IsDisabled);
                Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                    banditParty.Ai,
                    out var disabledAttackTimes));
                Assert.True(disabledAttackTimes.ContainsKey(playerParty));
                Assert.False(disabledAttackTimes[playerParty].IsPast);
                Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                    joiningBanditParty.Ai,
                    out var joiningBanditDisabledAttackTimes));
                Assert.True(joiningBanditDisabledAttackTimes.ContainsKey(playerParty));
                Assert.False(joiningBanditDisabledAttackTimes[playerParty].IsPast);
            });
        }
        finally
        {
            Server.Call(() =>
            {
                if (Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(banditParty);
                if (Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(joiningBanditParty);
            });
        }

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void BanditSafePassage_Failure_CommitsAfterSafePassageIsInstalled(
        bool failBeforeSafePassageIsInstalled,
        bool failDuringGoldDispatch)
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;
        const int offeredGold = 250;
        const string requestId = "bandit-post-apply-failure";

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty("E2EBanditPostApplyFailure");
        var banditPartyId = GetPartyBaseId(Server, banditMobilePartyId);
        var harmony = new Harmony($"e2e.bandit-post-apply.{Guid.NewGuid():N}");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(banditParty.MapFaction, playerParty.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                playerPartyId,
                banditParty,
                banditPartyId,
                engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();

        if (failBeforeSafePassageIsInstalled)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(DefaultMobilePartyAIModelPatches),
                    nameof(DefaultMobilePartyAIModelPatches.PreventAttacksUntil)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyInteractionFlowTests),
                    nameof(ThrowBeforeBanditSafePassageMutation)));
        }
        else if (failDuringGoldDispatch)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnHeroOrPartyTradedGold)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyInteractionFlowTests),
                    nameof(ThrowDuringBanditGoldDispatch)));
        }
        else
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(ConversationPartyHold),
                    nameof(ConversationPartyHold.EndEngagement),
                    new[] { typeof(ConversationPartyTracker), typeof(object) }),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyInteractionFlowTests),
                    nameof(ThrowAfterBanditBarterMutation)));
        }

        try
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
                banditMobilePartyId,
                offeredGold,
                Array.Empty<ItemRosterElementData>(),
                Array.Empty<TroopRosterElementData>(),
                requestId)));
            if (!failDuringGoldDispatch)
                TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>());
            Assert.Equal(!failBeforeSafePassageIsInstalled, result.Accepted);
            Assert.Equal(requestId, result.RequestId);
            var expectedPlayerGold = failBeforeSafePassageIsInstalled
                ? initialPlayerGold
                : initialPlayerGold - offeredGold;
            var expectedBanditGold = failBeforeSafePassageIsInstalled
                ? initialBanditGold
                : initialBanditGold + offeredGold;
            Assert.Equal(expectedPlayerGold, result.PlayerGold);
            AssertBanditBarterGold(
                Server,
                playerHeroId,
                banditMobilePartyId,
                expectedPlayerGold,
                expectedBanditGold);

            if (failDuringGoldDispatch)
            {
                foreach (var environmentClient in Clients)
                {
                    environmentClient.Call(() =>
                    {
                        Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                        Assert.Equal(expectedPlayerGold, playerHero.Gold);
                    });
                }

                Server.Call(() =>
                {
                    Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _));
                    Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
                    Assert.False(banditParty.Ai.IsDisabled);
                });
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Server.Call(() =>
            {
                ConversationPartyHold.EndEngagement(Server.Resolve<ConversationPartyTracker>(), client.NetPeer);
                if (Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(banditParty);
            });
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void BanditSafePassage_Underpayment_IsRejectedWithoutEffects()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            banditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(banditParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            playerGold: 1,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-underpayment")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal("bandit-underpayment", result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;

            Assert.DoesNotContain(banditMobilePartyId, interactions.PlayerInteractedBandits[playerHeroId].Keys);
            Assert.True(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), engagement.PartyId);
            Assert.True(banditParty.Ai.IsDisabled);
            Assert.False(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes) && disabledAttackTimes.ContainsKey(playerParty));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
    }

    [Fact]
    public void BanditSafePassage_PlayerAttackedBandit_IsRejectedWithoutEffects()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            playerParty.SetMoveEngageParty(banditParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(playerParty.Party, banditParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(playerPartyId, allowed.AttackerId);
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            playerGold: 250,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-wrong-side")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.False(result.Accepted);

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;

            Assert.DoesNotContain(banditMobilePartyId, interactions.PlayerInteractedBandits[playerHeroId].Keys);
            Assert.False(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes) && disabledAttackTimes.ContainsKey(playerParty));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
    }

    [Fact]
    public void ExistingBattleJoin_WithMissionMember_UsesExistingAllowPath()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var mapEventSideId = CreateServerMapEventSide();

        Server.SimulateMessage(client2.NetPeer, new NetworkMissionEntered("PlayerTwo", "live-battle", 0));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventSide>(mapEventSideId, out var side));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            responderParty.MapEventSide = side;
        }, MapEventDisabledMethods);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(initiatorPartyId, allowed.AttackerId);
        Assert.Equal(responderPartyId, allowed.DefenderId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
    }

    [Fact]
    public void PlayerAwaitingBattleMissionExit_BlocksEncountersUntilMissionLeft()
    {
        var (_, client2, _, responderPartyId) = CreateTwoPlayerParties();
        var aiPartyId = CreateMobilePartyBase();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        const string concludedBattleId = "concluded-battle";

        Server.SimulateMessage(client2.NetPeer, new NetworkMissionEntered("PlayerTwo", "stale-battle", 0));
        Server.SimulateMessage(client2.NetPeer, new NetworkMissionEntered("PlayerTwo", concludedBattleId, 0));
        Server.SimulateMessage(client2.NetPeer, new NetworkMissionLeft("PlayerTwo", "stale-battle"));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(aiPartyId, out var aiParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.False(InvokeEncounterPrefix("StartPartyEncounterPrefix", aiParty, responderParty));
            Assert.False(InvokeEncounterPrefix("Prefix", responderParty.MobileParty, settlement));
        });

        RequestInteraction(client2, responderPartyId, aiPartyId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>().Single();
        Assert.Equal(ConversationDeniedReason.PlayerUnavailable, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());

        Server.NetworkSentMessages.Clear();
        Server.SimulateMessage(client2.NetPeer, new NetworkMissionLeft("PlayerTwo", concludedBattleId));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(InvokeEncounterPrefix("Prefix", responderParty.MobileParty, settlement));
        });
        RequestInteraction(client2, responderPartyId, aiPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
    }

    private (EnvironmentInstance client1, EnvironmentInstance client2, string initiatorPartyId, string responderPartyId) CreateTwoPlayerParties()
    {
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        return (client1, client2, initiatorPartyId, responderPartyId);
    }

    // The two traders of a player-party interaction test and their heroes and parties.
    private sealed record TwoPlayerParties(
        EnvironmentInstance Client1,
        EnvironmentInstance Client2,
        string InitiatorHeroId,
        string ResponderHeroId,
        string InitiatorPartyId,
        string ResponderPartyId);

    private TwoPlayerParties CreateTwoPlayerPartiesWithHeroes()
    {
        var clients = Clients.ToArray();
        var client1 = clients[0];
        var client2 = clients[1];

        client1.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        client2.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");

        var (initiatorHeroId, initiatorMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (responderHeroId, responderMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("PlayerOne", client1.NetPeer);
            playerManager.BindRegisteredPeer("PlayerTwo", client2.NetPeer);
        });

        return new TwoPlayerParties(
            client1,
            client2,
            initiatorHeroId,
            responderHeroId,
            GetPartyBaseId(Server, initiatorMobilePartyId),
            GetPartyBaseId(Server, responderMobilePartyId));
    }

    private void SetMainParty(EnvironmentInstance instance, string partyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.NotNull(party.MobileParty);
            Campaign.Current.MainParty = party.MobileParty;
        }, MapEventDisabledMethods);
    }

    private static void PrepareSiegeStrategiesMenu(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu("menu_siege_strategies", "Siege strategies", _ => { });
            starter.AddGameMenu("encounter", "Encounter", _ => { });

            var state = Game.Current.GameStateManager.CreateState<MapState>();
            state._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            state._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("menu_siege_strategies");
            Game.Current.GameStateManager._gameStates.Add(state);
        });
    }

    private (string SiegeEventId, string SettlementId, string LeaderPartyId) CreateSyncedSiege(
        string? leaderMobilePartyId = null)
    {
        var siegeCreationDisabledMethods = new[]
        {
            AccessTools.Method(typeof(MobileParty), nameof(MobileParty.OnPartyJoinedSiegeInternal)),
            AccessTools.Method(typeof(BesiegerCamp), nameof(BesiegerCamp.InitializeSiegeEventSide)),
            AccessTools.Method(typeof(Settlement), nameof(Settlement.InitializeSiegeEventSide)),
        };
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        leaderMobilePartyId ??= TestEnvironment.CreateRegisteredObject<MobileParty>();
        var leaderPartyId = GetPartyBaseId(Server, leaderMobilePartyId);

        string? siegeEventId = null;
        string? campId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderMobilePartyId, out var leader));

            var siegeEvent = new SiegeEvent(settlement, leader);
            Assert.NotNull(siegeEvent.BesiegerCamp);

            Assert.True(Server.ObjectManager.TryGetId(siegeEvent, out siegeEventId));
            Assert.True(Server.ObjectManager.TryGetId(siegeEvent.BesiegerCamp, out campId));
        }, siegeCreationDisabledMethods);

        Assert.NotNull(siegeEventId);
        Assert.NotNull(campId);

        // The headless fixture suppresses OnPartyJoinedSiegeInternal, so wire the already-synced graph's
        // membership on each replica without replacing any registered siege object.
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<SiegeEvent>(siegeEventId!, out var siegeEvent));
                Assert.True(instance.ObjectManager.TryGetObject<BesiegerCamp>(campId!, out var camp));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(leaderPartyId, out var leaderParty));
                Assert.NotNull(leaderParty.MobileParty);

                using (new AllowedThread())
                {
                    leaderParty.MobileParty._besiegerCamp = camp;
                    camp._leaderParty = leaderParty.MobileParty;
                    if (!camp._besiegerParties.Contains(leaderParty.MobileParty))
                        camp._besiegerParties.Add(leaderParty.MobileParty);
                }

                Assert.Same(camp, siegeEvent.BesiegerCamp);
                Assert.Same(settlement, siegeEvent.BesiegedSettlement);
                Assert.Same(siegeEvent, camp.SiegeEvent);
                Assert.Same(leaderParty.MobileParty, camp.LeaderParty);
            }, MapEventDisabledMethods);
        }

        return (siegeEventId!, settlementId, leaderPartyId);
    }

    private PlayerEncounter PrepareClientSiegeEncounter(
        EnvironmentInstance client,
        string playerPartyId,
        string settlementId,
        bool enterSettlement = true)
    {
        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);

        PlayerEncounter? encounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.NotNull(playerParty.MobileParty);

            using (new AllowedThread())
            {
                if (enterSettlement)
                    playerParty.MobileParty._currentSettlement = settlement;
                else
                    playerParty.MobileParty._currentSettlement = null;
                Hero.MainHero._partyBelongedTo = playerParty.MobileParty;
            }

            if (Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>() == null)
            {
                Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(
                    new CampaignBehaviorBase[] { new EncounterGameMenuBehavior() }));
            }

            encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter.EncounterSettlementAux = settlement;
            Campaign.Current.PlayerEncounter = encounter;

            if (enterSettlement)
            {
                Assert.Same(settlement, Settlement.CurrentSettlement);
                Assert.Same(settlement, Hero.MainHero.CurrentSettlement);
                Assert.Same(settlement.SiegeEvent, PlayerSiege.PlayerSiegeEvent);
            }
            else
            {
                Assert.Null(playerParty.MobileParty.CurrentSettlement);
                Assert.Null(Hero.MainHero.CurrentSettlement);
                Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            }
        }, MapEventDisabledMethods);

        Assert.NotNull(encounter);
        return encounter!;
    }

    private void PrepareBreakInDefenderEligibility(
        string playerPartyId,
        string settlementId,
        string siegeLeaderPartyId)
    {
        var defenderClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var attackerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(siegeLeaderPartyId, out var siegeLeaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(defenderClanId, out var defenderClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(attackerClanId, out var attackerClan));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(townId, out var town));
            Assert.NotNull(playerParty.MobileParty);
            Assert.NotNull(siegeLeaderParty.MobileParty);

            playerParty.LeaderHero.Clan = defenderClan;
            playerParty.MobileParty.ActualClan = defenderClan;
            siegeLeaderParty.LeaderHero.Clan = attackerClan;
            siegeLeaderParty.MobileParty.ActualClan = attackerClan;
            SetupFief(settlement, town, playerParty);
            VillageHostileFactionStanceHelper.ApplyWarStance(
                siegeLeaderParty.MapFaction,
                playerParty.MapFaction);

            Assert.True(settlement.SiegeEvent.CanPartyJoinSide(
                playerParty,
                BattleSideEnum.Defender));
        }, MapEventDisabledMethods);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(
                    playerPartyId,
                    out var playerParty));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(
                    settlementId,
                    out var settlement));
                Assert.True(instance.ObjectManager.TryGetObject<Town>(
                    townId,
                    out var town));
                Assert.NotNull(playerParty.MobileParty);
                using (new AllowedThread())
                {
                    settlement.Town = town;
                    settlement.SetSettlementComponent(town);
                    playerParty.MobileParty._currentSettlement = null;
                }
            });
        }
    }

    private static void AssertPartyOutsideSettlement(
        EnvironmentInstance instance,
        string playerMobilePartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(
                playerMobilePartyId,
                out var playerParty));
            Assert.Null(playerParty.CurrentSettlement);
        });
    }

    private static void AssertPartyEnteredSettlement(
        EnvironmentInstance instance,
        string playerMobilePartyId,
        string settlementId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(
                playerMobilePartyId,
                out var playerParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(
                settlementId,
                out var settlement));
            Assert.Same(settlement, playerParty.CurrentSettlement);
        });
    }

    private void MarkPartyPending(
        EnvironmentInstance client,
        string mapEventId,
        string partyId)
    {
        client.SimulateMessage(
            Server.NetPeer,
            new NetworkMapEventPartyPending(mapEventId, partyId));

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.True(client.Resolve<IMapEventInitializationBarrier>().IsPartyPending(party));
            Assert.False(PendingMapEventPartyMovementPatch.CanAdvancePosition(party));
        });
    }

    private sealed class ReliableMessageDeliveryBlocker<TMessage> : IDisposable
        where TMessage : IMessage
    {
        private static readonly MethodInfo DeliveryMethod = AccessTools.Method(
            typeof(TestNetworkRouter),
            nameof(TestNetworkRouter.SendReliablePayload),
            new[] { typeof(NetPeer), typeof(NetPeer), typeof(byte[]) });

        private readonly Harmony harmony = new($"reliable-message-blocker-{typeof(TMessage).Name}-{Guid.NewGuid()}");

        public ReliableMessageDeliveryBlocker()
        {
            harmony.Patch(
                DeliveryMethod,
                prefix: new HarmonyMethod(typeof(ReliableMessageDeliveryBlocker<TMessage>), nameof(AllowDelivery)));
        }

        public void Dispose()
        {
            harmony.Unpatch(DeliveryMethod, HarmonyPatchType.Prefix, harmony.Id);
        }

        private static bool AllowDelivery(ref byte[] payload)
        {
            if (!GameInterface.ContainerProvider.TryResolve<ICommonSerializer>(out var serializer))
                return true;

            object received = serializer.Deserialize(payload);
            if (received is IMessage message)
                return message is not TMessage;
            if (received is not AggregateMessagePacket aggregate || aggregate.Messages == null)
                return true;

            byte[][] deliverable = aggregate.Messages
                .Where(inner => serializer.Deserialize<IMessage>(inner) is not TMessage)
                .ToArray();
            if (deliverable.Length == 0)
                return false;

            payload = deliverable.Length == 1
                ? deliverable[0]
                : serializer.Serialize(new AggregateMessagePacket(deliverable));
            return true;
        }
    }

    private static MethodBase GetNetworkRoutingMethod()
    {
        var method = AccessTools.Method(
            typeof(TestNetworkRouter),
            nameof(TestNetworkRouter.SendReliablePayload),
            new[] { typeof(NetPeer), typeof(NetPeer), typeof(byte[]) });
        Assert.NotNull(method);
        return method;
    }

    private static MethodBase GetDirectNetworkRoutingMethod()
    {
        var method = AccessTools.Method(
            typeof(TestNetworkRouter),
            nameof(TestNetworkRouter.SendReliablePayload),
            new[] { typeof(NetPeer), typeof(NetPeer), typeof(byte[]) });
        Assert.NotNull(method);
        return method;
    }

    private static void ResetConversationRequestCooldown(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var handler = client.Resolve<ConversationRequestHandler>();
            var field = AccessTools.Field(
                typeof(ConversationRequestHandler),
                "lastRequestSentUtc");
            Assert.NotNull(field);
            field.SetValue(handler, DateTime.MinValue);
        });
    }

    private static string? GetPendingConversationRequestId(EnvironmentInstance client)
    {
        string? requestId = null;
        client.Call(() =>
        {
            var handler = client.Resolve<ConversationRequestHandler>();
            var field = AccessTools.Field(
                typeof(ConversationRequestHandler),
                "pendingConversationRequestId");
            Assert.NotNull(field);
            requestId = (string?)field.GetValue(handler);
        });
        return requestId;
    }

    private static string? GetActiveConversationRequestId(EnvironmentInstance client)
    {
        string? requestId = null;
        client.Call(() =>
        {
            var handler = client.Resolve<ConversationRequestHandler>();
            var field = AccessTools.Field(
                typeof(ConversationRequestHandler),
                "activeConversationRequestId");
            Assert.NotNull(field);
            requestId = (string?)field.GetValue(handler);
        });
        return requestId;
    }

    private static bool ForceImmediateBattleEncounterMenu(
        ref string __result,
        ref bool startBattle,
        ref bool joinBattle)
    {
        __result = "encounter";
        startBattle = true;
        joinBattle = false;
        return false;
    }

    private static void PublishConversationEnded()
        => MessageBroker.Instance.Publish(null, new ConversationEnded());

    private static void BlockPvpNotificationDrain()
        => beforePvpNotificationDrain?.Invoke();

    private static bool RecordPartyEncounter(PartyBase attacker, PartyBase defender)
    {
        if (Common.ModInformation.IsServer) recordedPartyEncounters?.Add((attacker, defender));
        return false;
    }

    private static bool SuppressNetworkRouting() => false;

    private static void InvokeSallyOutConsequence()
    {
        var method = AccessTools.Method(typeof(EncounterGameMenuBehavior), "sally_out_consequence");
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>();
        method.Invoke(behavior, Array.Empty<object>());
    }

    private static void InvokeBreakInContinuation()
    {
        var method = AccessTools.Method(
            typeof(EncounterGameMenuBehavior),
            "break_in_debrief_continue_on_consequence");
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>();
        method.Invoke(behavior, new object?[] { null });
    }

    private void AssertApprovedSiegeEncounter(
        EnvironmentInstance client,
        PlayerEncounter capturedEncounter,
        string settlementId,
        string leaderPartyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(leaderPartyId, out var leaderParty));

            Assert.NotSame(capturedEncounter, PlayerEncounter.Current);
            Assert.Same(leaderParty, PlayerEncounter.EncounteredParty);
            Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            Assert.False(PendingMapEventPartyMovementPatch.CanAdvancePosition(leaderParty));
        }, MapEventDisabledMethods);
    }

    // Two feuding clan leaders in a trade where both have offered to end the feud, with the server's sent messages from the offers
    private (EnvironmentInstance client1, EnvironmentInstance client2, string initiatorHeroId, string sessionId, string initiatorPartyId, string responderPartyId)
        StartBloodFeudTrade(BloodFeudData initiatorFeud, BloodFeudData responderFeud, int initiatorOfferedGold = 0)
    {
        var (client1, client2, initiatorHeroId, responderHeroId, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            // Feuds belong to the players' clans, so the registered player heroes join the party leaders' clans
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<Hero>(initiatorHeroId).Clan = Server.GetRegisteredObject<Clan>(initiatorClanId);
                Server.GetRegisteredObject<Hero>(responderHeroId).Clan = Server.GetRegisteredObject<Clan>(responderClanId);
            }

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[initiatorClanId] = new() { [responderClanId] = initiatorFeud };
            feuds[responderClanId] = new() { [initiatorClanId] = responderFeud };
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredGold: initiatorOfferedGold,
            offeredBloodFeudSettlement: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredBloodFeudSettlement: true)));

        return (client1, client2, initiatorHeroId, sessionId, initiatorPartyId, responderPartyId);
    }

    private string StartTrade(
        EnvironmentInstance client1,
        EnvironmentInstance client2,
        string initiatorPartyId,
        string responderPartyId,
        PlayerPartyInteractionOption tradeOption = PlayerPartyInteractionOption.TradeProposal)
    {
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, tradeOption);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        return sessionId;
    }

    // Builds the initiator's barter screen with new troop stacks and runs an action on it as that player.
    private void RunOnInitiatorBarterScreen(TwoPlayerParties parties, int troopStacks, Action<PlayerPartyBarterVM> action)
        => RunOnInitiatorBarterScreen(parties, CreateTroops(troopStacks), action);

    // Builds the initiator's barter screen with a stack of each troop, runs an action on it as that player, then drains the flush it scheduled.
    private void RunOnInitiatorBarterScreen(TwoPlayerParties parties, string[] troopIds, Action<PlayerPartyBarterVM> action)
    {
        var client = parties.Client1;

        RunOnBarterScreen(client, parties.InitiatorPartyId, parties.ResponderPartyId, barterData =>
        {
            foreach (var troopId in troopIds)
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                barterData.AddBarterable<PlayerPartyTroopBarterGroup>(
                    new PlayerPartyTroopBarterable(
                        barterData.OffererHero,
                        barterData.OtherHero,
                        barterData.OffererParty,
                        barterData.OtherParty,
                        new TroopRosterElement(troop) { _number = TroopStackSize }),
                    false);
            }
        }, action);
    }

    // Builds a trader's barter screen with what addBarterables puts on it, runs an action on it as that player, then drains the flush it scheduled.
    private static void RunOnBarterScreen(
        EnvironmentInstance client,
        string partyId,
        string otherPartyId,
        Action<BarterData> addBarterables,
        Action<PlayerPartyBarterVM> action,
        IEnumerable<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(otherPartyId, out var otherParty));

            var barterData = new BarterData(party.LeaderHero, otherParty.LeaderHero, party, otherParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            addBarterables(barterData);

            using var playerContext = new BarterPlayerContext(party.LeaderHero, party.MobileParty);
            action(new PlayerPartyBarterVM(barterData, client.Resolve<IPlayerPartyTradeContext>()));
        }, disabledMethods);
        client.PumpGameThread();
    }

    // Puts the initiator's modified and plain stacks of one item, its gold and a fief on either trader's barter screen.
    private static void AddInitiatorItemGoldAndFief(
        EnvironmentInstance client,
        BarterData barterData,
        bool initiatorIsOfferer,
        string itemId,
        string modifierId,
        string settlementId)
    {
        Assert.True(client.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
        Assert.True(client.ObjectManager.TryGetObject<ItemModifier>(modifierId, out var modifier));
        Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

        var (initiator, responder) = initiatorIsOfferer
            ? (barterData.OffererHero, barterData.OtherHero)
            : (barterData.OtherHero, barterData.OffererHero);
        var (initiatorParty, responderParty) = initiatorIsOfferer
            ? (barterData.OffererParty, barterData.OtherParty)
            : (barterData.OtherParty, barterData.OffererParty);

        barterData.AddBarterable<ItemBarterGroup>(
            new ItemBarterable(initiator, responder, initiatorParty, responderParty, new ItemRosterElement(item, 5, modifier), 0),
            false);
        barterData.AddBarterable<ItemBarterGroup>(
            new ItemBarterable(initiator, responder, initiatorParty, responderParty, new ItemRosterElement(item, 5), 0),
            false);
        barterData.AddBarterable<GoldBarterGroup>(new GoldBarterable(initiator, responder, initiatorParty, responderParty, 100), false);
        barterData.AddBarterable<FiefBarterGroup>(new FiefBarterable(settlement, initiator, responder), false);
    }

    // Puts a local barter item on the offer at an amount, the way dragging it across and setting its count does.
    private static void OfferLocalItem(BarterVM barterVM, BarterItemVM item, int amount)
    {
        item.Barterable.SetIsOffered(true);
        barterVM.RightOfferList.Add(item);
        item.CurrentOfferedAmount = amount;
    }

    // Whether a barterable is an item stack with a modifier.
    private static bool IsModifiedStack(Barterable barterable)
        => barterable is ItemBarterable itemBarterable && itemBarterable.ItemRosterElement.EquipmentElement.ItemModifier != null;

    // Registers troops on every instance for a barter screen's troop stacks.
    private string[] CreateTroops(int count)
        => Enumerable.Range(0, count)
            .Select(_ => TestEnvironment.CreateRegisteredObject<CharacterObject>())
            .ToArray();

    // Puts the first of the local party's troop stacks on the offer, the way dragging it across does.
    private static BarterItemVM OfferFirstTroopStack(PlayerPartyBarterVM barterVM)
    {
        var item = barterVM.RightTroopList[0];
        item.Barterable.SetIsOffered(true);
        barterVM.RightOfferList.Add(item);
        return item;
    }

    private Action CaptureOpenedBarters(Dictionary<PartyBase, BarterData> barters)
    {
        void CaptureBarter(BarterData data) => barters.Add(data.OffererParty, data);
        foreach (var client in Clients)
            client.Call(() => BarterManager.Instance.BarterBegin += CaptureBarter);

        return () =>
        {
            foreach (var client in Clients)
                client.Call(() => BarterManager.Instance.BarterBegin -= CaptureBarter);
        };
    }

    // Records the initiator's grain count on every barter the trader opens, and returns the unsubscribe.
    private static Action CaptureOpenedGrain(EnvironmentInstance trader, string initiatorPartyId, List<int> openedGrain)
    {
        Action unsubscribe = null!;

        trader.Call(() =>
        {
            Assert.True(trader.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            var barterManager = BarterManager.Instance;
            BarterManager.BarterBeginEventDelegate capture = barterData => openedGrain.AddRange(GetOfferedGrainAmounts(barterData, initiatorParty));
            barterManager.BarterBegin += capture;
            unsubscribe = () => barterManager.BarterBegin -= capture;
        });

        return unsubscribe;
    }

    // Reads the grain stack sizes this party brings to the barter.
    private static IEnumerable<int> GetOfferedGrainAmounts(BarterData barterData, PartyBase party)
        => barterData
            .GetBarterables()
            .OfType<ItemBarterable>()
            .Where(barterable => barterable.OriginalParty == party &&
                                 barterable.ItemRosterElement.EquipmentElement.Item == DefaultItems.Grain)
            .Select(barterable => barterable.ItemRosterElement.Amount);

    private string CreateMobilePartyBase()
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        return GetPartyBaseId(Server, mobilePartyId);
    }

    private (string heroId, string mobilePartyId) CreatePlayerPartyWithRegisteredLeader(string controllerId)
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? heroId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.NotNull(party.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroId));
        });

        Assert.NotNull(heroId);
        RegisterAsPlayerParty(controllerId, heroId!, mobilePartyId);
        return (heroId!, mobilePartyId);
    }

    private (string heroId, string mobilePartyId, string partyId) CreateAiPartyWithRegisteredLeader()
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? heroId = null;
        string? partyId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.NotNull(party.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroId));
            Assert.True(Server.ObjectManager.TryGetId(party.Party, out partyId));
        });

        Assert.NotNull(heroId);
        Assert.NotNull(partyId);
        return (heroId!, mobilePartyId, partyId!);
    }

    private string CreateBanditParty(string stringId = "E2EBanditSafePassage")
    {
        string? banditPartyId = null;

        Server.Call(() =>
        {
            var clan = GameObjectCreator.CreateInitializedObject<Clan>();
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            var banditParty = BanditPartyComponent.CreateBanditParty(
                stringId,
                clan,
                hideout,
                isBossParty: false,
                pt: null,
                new CampaignVec2(Vec2.Zero, true));

            Assert.True(Server.ObjectManager.TryGetId(banditParty, out banditPartyId));
            Assert.True(banditParty.IsBandit);
        });

        Assert.NotNull(banditPartyId);
        return banditPartyId!;
    }

    private static void AssertBanditBarterGold(
        EnvironmentInstance instance,
        string playerHeroId,
        string banditPartyId,
        int expectedPlayerGold,
        int expectedBanditGold)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(banditPartyId, out var banditParty));
            Assert.Equal(expectedPlayerGold, playerHero.Gold);
            Assert.Equal(expectedBanditGold, banditParty.PartyTradeGold);
        });
    }

    private void PreparePlayerPartyForCapture(string heroId, string partyId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));

            using (new AllowedThread())
            {
                party.MobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = party.MobileParty;
                party.MobileParty.ChangePartyLeader(hero);
            }
        });
    }

    private static string GetMobilePartyId(EnvironmentInstance instance, string partyId)
    {
        string? mobilePartyId = null;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.NotNull(party.MobileParty);
            Assert.True(instance.ObjectManager.TryGetId(party.MobileParty, out mobilePartyId));
        });

        Assert.NotNull(mobilePartyId);
        return mobilePartyId!;
    }

    private IReadOnlyList<MethodBase> HostileDemandSurrenderDisabledMethods()
        => MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(DefaultBattleRewardModel), nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties)))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyPrisoners"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyShips"))
            .Append(AccessTools.Method(typeof(MapEvent), "CalculateMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "CommitCalculatedMapEventResults"))
            .ToList();

    private IReadOnlyList<MethodBase> HostileEncounterFinalizeDisabledMethods()
        => MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .Append(AccessTools.Method(typeof(MobileParty), nameof(MobileParty.TeleportPartyToOutSideOfEncounterRadius)))
            .ToList();

    private void AssertHostileEncounterTornDown(EnvironmentInstance instance, string partyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.Null(party.MapEventSide);
            Assert.Null(party.MapEvent);
            Assert.Null(PlayerEncounter.Current);
        }, MapEventDisabledMethods);
    }

    private void AssertCapturedPlayerPartyParked(EnvironmentInstance instance, string partyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.Null(party.MapEventSide);
            Assert.Null(party.MapEvent);
            Assert.NotNull(party.MobileParty);
            Assert.False(party.MobileParty.IsActive);
            Assert.Null(party.LeaderHero);
            Assert.Equal(0, party.MemberRoster.TotalManCount);
            Assert.Equal(0, party.PrisonRoster.TotalManCount);
            Assert.Null(PlayerEncounter.Current);
        }, MapEventDisabledMethods);
    }

    private void RequestInteraction(
        EnvironmentInstance client,
        string initiatorPartyId,
        string responderPartyId,
        IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
            client.Resolve<INetwork>().SendAll(new NetworkRequestConversation(
                responderPartyId,
                initiatorPartyId,
                forcePlayerOutFromSettlement: false,
                ConversationRestartSource.PlayerEncounter,
                false,
                requestId: "e2e-conversation-request")),
            disabledMethods);
    }

    private static string CaptureConversationRestart(EnvironmentInstance client)
    {
        string? requestId = null;
        client.Call(() =>
            requestId = client.Resolve<IConversationRestartContextTracker>().Capture(PlayerEncounter.Current));

        Assert.NotNull(requestId);
        return requestId!;
    }

    private static MapEvent? InvokePatchedStartBattleInternal(PlayerEncounter encounter)
    {
        var method = AccessTools.Method(typeof(PlayerEncounter), "StartBattleInternal");
        Assert.NotNull(method);
        return (MapEvent?)method.Invoke(encounter, new object[method.GetParameters().Length]);
    }

    private static void InvokePatchedEncounterAttack()
    {
        var method = AccessTools.Method(typeof(MenuHelper), nameof(MenuHelper.EncounterAttackConsequence));
        Assert.NotNull(method);
        method.Invoke(null, new object[method.GetParameters().Length]);
    }

    private void DeliverConversationApproval(
        EnvironmentInstance client,
        string playerPartyId,
        string targetPartyId,
        string requestId,
        ConversationRestartSource source,
        bool forcePlayerOutFromSettlement,
        params MethodBase[] additionalDisabledMethods)
    {
        var disabledMethods = MapEventDisabledMethods
            .Concat(additionalDisabledMethods)
            .ToList();

        client.Call(() =>
            client.SimulateMessage(Server.NetPeer, new NetworkAllowConversation(
                targetPartyId,
                playerPartyId,
                forcePlayerOutFromSettlement,
                source,
                requestId)),
            disabledMethods);
    }

    private static bool InvokeEncounterPrefix(string methodName, params object[] arguments)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
        var prefix = AccessTools.Method(patchType, methodName);
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, arguments)!;
    }

    private void PublishConversationRequest(
        EnvironmentInstance client,
        string initiatorPartyId,
        string responderPartyId,
        IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            client.Resolve<IMessageBroker>().Publish(this, new ConversationRequested(
                responderParty,
                initiatorParty,
                forcePlayerOutFromSettlement: false,
                ConversationRestartSource.PlayerEncounter, 
                armyTalkEncounter: true));
        }, disabledMethods);
    }

    private void StartServerAiPartyEncounter(string aiPartyId, string playerPartyId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(aiPartyId, out var aiParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));

            EncounterManager.StartPartyEncounter(aiParty, playerParty);
        });
    }

    private void SubmitOption(
        EnvironmentInstance client,
        string sessionId,
        string partyId,
        PlayerPartyInteractionOption option,
        IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
            client.Resolve<INetwork>().SendAll(new NetworkSubmitPlayerPartyInteractionOption(sessionId, option, partyId)),
            disabledMethods);
    }

    private void SubmitDialogOption(
        EnvironmentInstance client,
        NetworkPlayerPartyInteractionState state,
        PlayerPartyInteractionOption option)
    {
        client.Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(state);
            PlayerPartyInteractionDialogState.Submit(option);
        });
    }

    private void OpenServiceOptions(
        EnvironmentInstance client,
        NetworkPlayerPartyInteractionState state)
    {
        client.Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(state);
            PlayerPartyInteractionDialogState.ShowServiceOptions();
        });
    }

    private void SubmitCurrentDialogOption(EnvironmentInstance client, PlayerPartyInteractionOption option)
    {
        client.Call(() => PlayerPartyInteractionDialogState.Submit(option));
    }

    private static void AssertInteractionStateCleared(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Assert.False(PlayerPartyInteractionDialogState.HasActiveState);
            Assert.False(client.Resolve<IPlayerPartyTradeContext>().IsActive);
        });
    }

    private void ClearPlayerPartyInteractionState()
    {
        Server.Call(ClearPlayerPartyInteractionStateForInstance);

        foreach (var client in Clients)
            client.Call(ClearPlayerPartyInteractionStateForInstance);
    }

    private static void ClearPlayerPartyInteractionStateForInstance()
    {
        PlayerPartyInteractionDialogState.Clear();
    }

    private static string GetPartyBaseId(EnvironmentInstance instance, string mobilePartyId)
    {
        string? partyBaseId = null;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(instance.ObjectManager.TryGetId(party.Party, out partyBaseId));
        });

        Assert.NotNull(partyBaseId);
        return partyBaseId!;
    }

    private static int GetItemAmount(PartyBase party, ItemObject itemObject)
    {
        foreach (var item in party.ItemRoster)
        {
            if (item.EquipmentElement.Item == itemObject)
                return item.Amount;
        }

        return 0;
    }

    private static IEnumerable<BarterItemVM> GetAllBarterItems(PlayerPartyBarterVM barterVM)
    {
        foreach (var list in new IEnumerable<BarterItemVM>[]
        {
            barterVM.LeftFiefList,
            barterVM.RightFiefList,
            barterVM.LeftPrisonerList,
            barterVM.RightPrisonerList,
            barterVM.LeftItemList,
            barterVM.RightItemList,
            barterVM.LeftOtherList,
            barterVM.RightOtherList,
            barterVM.LeftTroopList,
            barterVM.RightTroopList,
            barterVM.LeftDiplomaticList,
            barterVM.RightDiplomaticList,
            barterVM.LeftGoldList,
            barterVM.RightGoldList,
        })
        {
            if (list == null) continue;

            foreach (var item in list)
            {
                if (item != null) yield return item;
            }
        }
    }

    private static void ThrowAfterBarterAccepted()
        => throw new InvalidOperationException("Post-acceptance barter work failed.");

    private static void ThrowDuringMakePeaceDispatch()
        => throw new InvalidOperationException("Peace event dispatch failed after the factions became neutral.");

    private static void ThrowBeforeBanditSafePassageMutation()
        => throw new InvalidOperationException("Bandit safe-passage installation failed.");

    private static void ThrowDuringBanditGoldDispatch()
        => throw new InvalidOperationException("Bandit gold dispatch failed after payment.");

    private static void ThrowAfterBanditBarterMutation()
        => throw new InvalidOperationException("Post-apply bandit barter work failed.");

    private static void SetupFief(Settlement settlement, Town town, PartyBase ownerParty)
    {
        settlement.Town = town;
        settlement.SetSettlementComponent(town);
        town.OwnerClan = ownerParty.LeaderHero.Clan;
        town.IsOwnerUnassigned = false;
    }

    private void SetupResponderKingdomLeader(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
        });
    }

    private void SetupResponderKingdomLeaderAndInitiatorParty(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
            ChangeKingdomAction.ApplyByJoinFactionAsMercenary(initiatorParty.LeaderHero.Clan, kingdom, default(CampaignTime), 50, true);
            Assert.True(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    private void SetupResponderKingdomLeaderAndInitiatorPartyAsDifferentMercenaryKingdom(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var kingdomId2 = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId2, out var kingdom2));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
            ChangeKingdomAction.ApplyByJoinFactionAsMercenary(initiatorParty.LeaderHero.Clan, kingdom2, default(CampaignTime), 50, true);
            Assert.True(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
            Assert.NotEqual(initiatorParty.LeaderHero.Clan.Kingdom, responderParty.LeaderHero.Clan.Kingdom);
        });
    }

    private (string initiatorClanId, string responderClanId, string responderFactionId) AssignPeaceTradeLeaders(
        string initiatorPartyId, string responderPartyId, bool responderRulesKingdom)
    {
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);
        var responderFactionId = responderRulesKingdom ? TestEnvironment.CreateRegisteredObject<Kingdom>() : responderClanId;
        Server.Call(() =>
        {
            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId);

            // Stance keys order the two factions by id. The fixture creates both with id zero.
            initiator.LeaderHero.Clan.Id = new MBGUID(1);
            initiator.LeaderHero.Clan.SetLeader(initiator.LeaderHero);
            responder.LeaderHero.Clan.SetLeader(responder.LeaderHero);
            if (responderRulesKingdom)
            {
                var kingdom = Server.GetRegisteredObject<Kingdom>(responderFactionId);
                responder.LeaderHero.Clan.Kingdom = kingdom;
                kingdom.RulingClan = responder.LeaderHero.Clan;
            }
        });

        return (initiatorClanId, responderClanId, responderFactionId);
    }

    private (string initiatorClanId, string responderClanId) AssignDistinctClans(string initiatorPartyId, string responderPartyId)
    {
        var initiatorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var responderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(initiatorClanId, out var initiatorClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(responderClanId, out var responderClan));

            initiatorParty.LeaderHero.Clan = initiatorClan;
            responderParty.LeaderHero.Clan = responderClan;
            initiatorParty.MobileParty.ActualClan = initiatorClan;
            responderParty.MobileParty.ActualClan = responderClan;
            Assert.Equal(initiatorClan, initiatorParty.MapFaction);
            Assert.Equal(responderClan, responderParty.MapFaction);
        });

        return (initiatorClanId, responderClanId);
    }

    private string AssignSameClan(string initiatorPartyId, string responderPartyId)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(clanId, out var clan));

            initiatorParty.LeaderHero.Clan = clan;
            responderParty.LeaderHero.Clan = clan;
            initiatorParty.MobileParty.ActualClan = clan;
            responderParty.MobileParty.ActualClan = clan;
            Assert.Equal(clan, initiatorParty.MapFaction);
            Assert.Equal(clan, responderParty.MapFaction);
        });

        return clanId;
    }

    private void AssertWarDeclared(EnvironmentInstance instance, string initiatorFactionId, string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            var initiatorMapFaction = initiatorFaction!.MapFaction;
            var responderMapFaction = responderFaction!.MapFaction;
            Assert.NotNull(initiatorMapFaction);
            Assert.NotNull(responderMapFaction);
            Assert.True(
                VillageHostileFactionStanceHelper.HasWarStance(initiatorMapFaction, responderMapFaction),
                $"Expected {GetFactionDebugName(instance, initiatorMapFaction)} to be at war with {GetFactionDebugName(instance, responderMapFaction)}. InitiatorWarsContainsResponder={initiatorMapFaction.FactionsAtWarWith?.Contains(responderMapFaction) == true}, ResponderWarsContainsInitiator={responderMapFaction.FactionsAtWarWith?.Contains(initiatorMapFaction) == true}");
        });
    }

    private static void AssertWarListsContainEachOther(
        EnvironmentInstance instance,
        string initiatorFactionId,
        string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            Assert.Contains(responderFaction!.MapFaction, initiatorFaction!.MapFaction.FactionsAtWarWith);
            Assert.Contains(initiatorFaction.MapFaction, responderFaction.MapFaction.FactionsAtWarWith);
        });
    }

    private void AssertPeaceMade(EnvironmentInstance instance, string initiatorFactionId, string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            var initiatorMapFaction = initiatorFaction!.MapFaction;
            var responderMapFaction = responderFaction!.MapFaction;
            Assert.NotNull(initiatorMapFaction);
            Assert.NotNull(responderMapFaction);
            Assert.False(
                PlayerPartyPeaceBarterable.AreHostile(initiatorMapFaction, responderMapFaction),
                $"Expected {GetFactionDebugName(instance, initiatorMapFaction)} to be at peace with {GetFactionDebugName(instance, responderMapFaction)}. InitiatorWarsContainsResponder={initiatorMapFaction.FactionsAtWarWith?.Contains(responderMapFaction) == true}, ResponderWarsContainsInitiator={responderMapFaction.FactionsAtWarWith?.Contains(initiatorMapFaction) == true}");
        });
    }

    private string JoinBattleAgainstPlayerClan(EnvironmentInstance client, string partyId, string enemyClanId)
    {
        var pursuerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var joinerId = GetMobilePartyId(Server, partyId);
        Server.Call(() =>
        {
            var pursuer = Server.GetRegisteredObject<MobileParty>(pursuerId);
            pursuer.ActualClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            pursuer.LeaderHero.Clan = pursuer.ActualClan;
            Assert.False(pursuer.MapFaction.IsAtWarWith(Server.GetRegisteredObject<MobileParty>(joinerId).MapFaction));
        });

        var battle = CreateServerMapEvent(attackerId: pursuerId);
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<PartyBase>(partyId);
            party.MapEventSide = client.GetRegisteredObject<MapEvent>(battle.MapEventId).DefenderSide;
        }, MapEventDisabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);

        Server.Call(() =>
        {
            EnsureEncounterModel();
            StartAcceptedSimulation(client, battle, joinerId);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            mapEvent.RetreatingSide = BattleSideEnum.Defender;
            mapEvent.BattleState = BattleState.AttackerVictory;
            Server.Resolve<IMessageBroker>().Publish(client.NetPeer, new NetworkAdvanceBattleSimulation(battle.MapEventId, 1));
            Assert.True(mapEvent.IsFinalized);
        }, BattleResultDisabledMethods);
        return pursuerId;
    }

    private static void WithGlobalStrings(Action action)
    {
        var previousTexts = GameTexts._gameTextManager;
        try
        {
            GameTexts._gameTextManager = new GameTextManager();
            var strings = new XmlDocument();
            strings.Load(Path.Combine(AppContext.BaseDirectory, "global_strings.xml"));
            GameTexts._gameTextManager.LoadFromXML(strings);
            action();
        }
        finally
        {
            GameTexts._gameTextManager = previousTexts;
        }
    }

    private static ConversationSentence GetRegisteredTradeOption()
    {
        var campaign = Campaign.Current;
        var behavior = new PlayerPartyInteractionCampaignBehavior();
        behavior.RegisterEvents();
        try
        {
            CampaignEvents.Instance.OnSessionStart(new CampaignGameStarter(campaign.GameMenuManager, campaign.ConversationManager));
            return Assert.Single(campaign.ConversationManager._sentences, line =>
                (line.Id == "coop_player_party_interaction_trade" || line.Id == "coop_player_party_interaction_trade_peace") &&
                line.RunCondition());
        }
        finally
        {
            CampaignEvents.OnSessionLaunchedEvent.ClearListeners(behavior);
        }
    }

    private static BarterVM OfferPeace(EnvironmentInstance client, string partyId,
        Dictionary<PartyBase, BarterData> barters)
    {
        BarterVM screen = null!;
        // The headless fixture has no body data for the troop portraits.
        var troopPortrait = AccessTools.Method(typeof(PlayerPartyRosterStackBarterable), nameof(PlayerPartyRosterStackBarterable.GetVisualIdentifier));
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<PartyBase>(partyId);
            using var context = new BarterPlayerContext(party.LeaderHero, party.MobileParty);
            screen = new PlayerPartyBarterVM(barters[party], client.Resolve<IPlayerPartyTradeContext>());
            var peace = Assert.Single(screen.RightOtherList, item => item.Barterable is PlayerPartyPeaceBarterable);
            Assert.True(peace.IsItemTransferrable);
            screen.TransferItem(peace, false);
        }, new[] { troopPortrait });
        client.PumpGameThread();
        Assert.True(Assert.Single(client.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>()).OfferedPeace);
        return screen;
    }

    private void AssertPeaceBarterablesUnavailable(string initiatorPartyId, string responderPartyId)
    {
        Server.Call(() => Assert.Empty(GetPartyBarterables<PlayerPartyPeaceBarterable>(Server, initiatorPartyId, responderPartyId)));
    }

    private static T[] GetPartyBarterables<T>(EnvironmentInstance instance, string initiatorPartyId, string responderPartyId)
    {
        Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
        Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

        var barterData = new BarterData(
            initiatorParty.LeaderHero,
            responderParty.LeaderHero,
            initiatorParty,
            responderParty,
            null,
            0,
            false);

        PlayerPartyInteractionHandler.AddBarterGroups(barterData);
        PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
        PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

        return barterData.GetBarterables().OfType<T>().ToArray();
    }

    private void ReplaceResponderClanLeader(string responderPartyId)
    {
        var replacementLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(replacementLeaderId, out var replacementLeader));
            var responderClan = responderParty.LeaderHero.Clan;

            replacementLeader.Clan = responderClan;
            responderClan.SetLeader(replacementLeader);
            Assert.NotEqual(responderParty.LeaderHero, responderClan.Leader);
        });
    }
    private void AssertHostileEncounterMapEvent(
        EnvironmentInstance instance,
        string mapEventId,
        string initiatorPartyId,
        string responderPartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            Assert.Same(mapEvent, initiatorParty.MapEvent);
            Assert.Same(mapEvent, responderParty.MapEvent);
            Assert.Same(mapEvent.AttackerSide, initiatorParty.MapEventSide);
            Assert.Same(mapEvent.DefenderSide, responderParty.MapEventSide);
            Assert.Contains(mapEvent.AttackerSide.Parties, party => party.Party == initiatorParty);
            Assert.Contains(mapEvent.DefenderSide.Parties, party => party.Party == responderParty);

            if (initiatorParty.MobileParty?.IsControlledByThisInstance() == true ||
                responderParty.MobileParty?.IsControlledByThisInstance() == true)
            {
                var expectedSide = initiatorParty.MobileParty?.IsControlledByThisInstance() == true
                    ? BattleSideEnum.Attacker
                    : BattleSideEnum.Defender;
                var expectedOpponentSide = expectedSide == BattleSideEnum.Attacker
                    ? BattleSideEnum.Defender
                    : BattleSideEnum.Attacker;

                var expectedEncounteredParty = expectedSide == BattleSideEnum.Attacker
                    ? responderParty
                    : initiatorParty;

                Assert.NotNull(PlayerEncounter.Current);
                Assert.Same(mapEvent, PlayerEncounter.Battle);
                Assert.Same(initiatorParty, PlayerEncounter.Current._attackerParty);
                Assert.Same(responderParty, PlayerEncounter.Current._defenderParty);
                Assert.Same(expectedEncounteredParty, PlayerEncounter.EncounteredParty);
                Assert.Equal(expectedSide, PlayerEncounter.Current.PlayerSide);
                Assert.Equal(expectedOpponentSide, PlayerEncounter.Current.OpponentSide);
                Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            }
        }, MapEventDisabledMethods);
    }

    private static string GetFactionDebugName(EnvironmentInstance instance, IFaction faction)
    {
        if (instance.ObjectManager.TryGetId(faction, out var factionId))
            return $"{faction.GetType().Name}:{factionId}";

        return faction.GetType().Name;
    }

    private static bool TryGetFaction(EnvironmentInstance instance, string factionId, out IFaction? faction)
    {
        if (instance.ObjectManager.TryGetObject<Kingdom>(factionId, out var kingdom))
        {
            faction = kingdom;
            return true;
        }

        if (instance.ObjectManager.TryGetObject<Clan>(factionId, out var clan))
        {
            faction = clan;
            return true;
        }

        faction = null;
        return false;
    }

    private (string initiatorClanId, string responderClanId) MakePartiesHostile(string initiatorPartyId, string responderPartyId)
    {
        var initiatorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var responderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(initiatorClanId, out var initiatorClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(responderClanId, out var responderClan));

            initiatorParty.LeaderHero.Clan = initiatorClan;
            responderParty.LeaderHero.Clan = responderClan;
            initiatorClan.SetLeader(initiatorParty.LeaderHero);
            responderClan.SetLeader(responderParty.LeaderHero);
            initiatorParty.MobileParty.ActualClan = initiatorClan;
            responderParty.MobileParty.ActualClan = responderClan;
            VillageHostileFactionStanceHelper.ApplyWarStance(initiatorClan, responderClan);
            Assert.Equal(initiatorClan, initiatorParty.MapFaction);
            Assert.Equal(responderClan, responderParty.MapFaction);
            Assert.Contains(responderClan, initiatorClan.FactionsAtWarWith);
            Assert.Contains(initiatorClan, responderClan.FactionsAtWarWith);
        });

        return (initiatorClanId, responderClanId);
    }

    private static void WithPvpRules(bool blockLeave, int responseTimerSeconds, Action test) => WithModOptions(new ModOptionsData
    {
        PvpBlockLeave = blockLeave,
        PvpResponseTimerSeconds = responseTimerSeconds,
    }, test);

    private static void WithModOptions(ModOptionsData options, Action test)
    {
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(options);
        try
        {
            test();
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }
}
