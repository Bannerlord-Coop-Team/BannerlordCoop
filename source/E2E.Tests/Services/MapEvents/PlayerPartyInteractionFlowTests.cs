using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.Bandits.Messages;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Entity;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MapTracking;
using GameInterface.Services.MapTracking.Messages;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using Helpers;
using LiteNetLib;
using Missions.Messages;
using System.Reflection;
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
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks meeting requests, conversation approvals and encounters with other parties.</summary>
public class PlayerPartyInteractionFlowTests : PlayerPartyInteractionTestBase
{
    private static Action? beforePvpNotificationDrain;
    private static List<(PartyBase Attacker, PartyBase Defender)>? recordedPartyEncounters;

    public PlayerPartyInteractionFlowTests(ITestOutputHelper output) : base(output) { }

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
}
