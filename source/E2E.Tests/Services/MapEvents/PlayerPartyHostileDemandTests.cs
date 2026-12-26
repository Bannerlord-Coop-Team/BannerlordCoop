using Coop.Api.Messaging;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyComponents.Messages;
using GameInterface.Services.Stances.Messages;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks hostile demands, response deadlines and the resulting encounters.</summary>
public class PlayerPartyHostileDemandTests : PlayerPartyInteractionTestBase
{
    public PlayerPartyHostileDemandTests(ITestOutputHelper output) : base(output) { }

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

    private static void WithPvpRules(bool blockLeave, int responseTimerSeconds, Action test)
    {
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData
        {
            PvpBlockLeave = blockLeave,
            PvpResponseTimerSeconds = responseTimerSeconds,
        });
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
