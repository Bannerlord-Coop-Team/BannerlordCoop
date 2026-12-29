using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MapTracking;
using GameInterface.Services.MapTracking.Messages;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using Helpers;
using Missions.Messages;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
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
    public void ResponderCapturedDuringInteraction_EndsSessionForBothPlayers()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var responderMobilePartyId = GetMobilePartyId(Server, parties.ResponderPartyId);
        var captorPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        RequestInteraction(parties.Client1, parties.InitiatorPartyId, parties.ResponderPartyId);
        var started = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        parties.Client1.Call(() => Assert.Equal(started.SessionId, PlayerPartyInteractionDialogState.SessionId));

        DefeatPlayerPartyInBattle(parties.ResponderHeroId, responderMobilePartyId, captorPartyId);

        AssertCaptivity(Server, parties.ResponderHeroId, captorPartyId);
        // The clients share the static dialog state, so check delivery on each client too.
        foreach (var client in Clients)
        {
            var ended = Assert.Single(client.InternalMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
            Assert.Equal(started.SessionId, ended.SessionId);
            Assert.Equal(PlayerPartyInteractionOutcomeType.Left, ended.OutcomeType);
            AssertInteractionStateCleared(client);
        }
    }

    [Fact]
    public void SneakInCapture_EndsInteractionAndBlocksAnotherWhileThePartyWaits()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        Server.Call(() => SetupFief(
            Server.GetRegisteredObject<Settlement>(settlementId),
            Server.GetRegisteredObject<Town>(townId),
            Server.GetRegisteredObject<PartyBase>(parties.InitiatorPartyId)));
        PreparePlayerPartyForCapture(parties.ResponderHeroId, parties.ResponderPartyId);
        RequestInteraction(parties.Client1, parties.InitiatorPartyId, parties.ResponderPartyId);
        var started = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());

        Server.SimulateMessage(parties.Client2.NetPeer,
            new NetworkTakenPrisonerDuringSneakIn(parties.ResponderHeroId, settlementId));

        Server.Call(() =>
        {
            var prisoner = Server.GetRegisteredObject<Hero>(parties.ResponderHeroId);
            Assert.Same(Server.GetRegisteredObject<Settlement>(settlementId).Party, prisoner.PartyBelongedToAsPrisoner);
            Assert.True(Server.GetRegisteredObject<PartyBase>(parties.ResponderPartyId).MobileParty.IsActive);
        });
        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(started.SessionId, ended.SessionId);

        Server.NetworkSentMessages.Clear();
        RequestInteraction(parties.Client1, parties.InitiatorPartyId, parties.ResponderPartyId);
        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Assert.Equal(ConversationDeniedReason.PlayerUnavailable, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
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
            new[] { GetNetworkRoutingMethod() });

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
        PublishConversationRequest(client, playerPartyId, requestedAiPartyId, new[] { GetNetworkRoutingMethod() });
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
}
