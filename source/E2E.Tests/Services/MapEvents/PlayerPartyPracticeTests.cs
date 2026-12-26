using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks practice battles between players, from the question to the way out.</summary>
public partial class PlayerPartyPracticeTests : PlayerPartyInteractionTestBase
{
    private const string JoinerId = "Joiner";

    private readonly ModOptions optionsBeforeTest = ModConfigProvider.ModOptions;

    public PlayerPartyPracticeTests(ITestOutputHelper output) : base(output)
    {
        // Practice battles are off until the host turns them on.
        ModConfigProvider.ModOptions = new ModOptions(ModConfigProvider.ModOptions, practiceBattlesEnabled: true);
    }

    public override void Dispose()
    {
        ModConfigProvider.ModOptions = optionsBeforeTest;
        base.Dispose();
    }

    [Fact]
    public void PracticeBattle_AcceptedByResponder_StartsPracticeMapEventWithoutWar()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        // Each clan needs its own leader: the relation and the attack's penalty read the responder's faction leader.
        var (initiatorClanId, responderClanId, _) = AssignClanLeaders(initiatorPartyId, responderPartyId, responderRulesKingdom: false);
        var relationBefore = RelationToFactionLeaderOf(responderPartyId, initiatorPartyId);
        Server.NetworkSentMessages.Clear();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initialState = InitialStateOf(initiatorPartyId);
        Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);
        var sessionId = initialState.SessionId;
        using var talkCloses = RecordTalkCloses();

        // Both clients share one static dialogue state, so the initiator's deliveries are held back until the
        // responder's proposal and cleanup have been checked on their own.
        var router = Server.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client1.NetPeer);
        try
        {
            SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
            AssertResponderIsAskedWhileInitiatorWaits(client2, sessionId, initiatorPartyId, responderPartyId);

            SetMainParty(client1, initiatorPartyId);
            SetMainParty(client2, responderPartyId);
            MarkTalkOpened(client1, sessionId);
            MarkTalkOpened(client2, sessionId);
            // The outcome reaches the initiator a second after its waiting state, so each is checked on its own.
            router.SetLatency(Server.NetPeer, client1.NetPeer, TimeSpan.FromSeconds(1));
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
            AssertTalkEnded(client2, sessionId);
            client1.Call(() => Assert.True(client1.Resolve<PlayerPartyInteractionHandler>().IsTalkOpen(sessionId)));
        }
        finally
        {
            router.ClearLatency(Server.NetPeer, client1.NetPeer);
            router.ResumeLink(Server.NetPeer, client1.NetPeer);
        }
        AssertInitiatorWaitsUntilTheOutcomeArrives(router, client1, sessionId, initiatorPartyId, MapEventDisabledMethods);

        var mapEventId = AssertOutcomeWasSentBeforeTheBattle();
        // Each party was already in the battle when its opened talk ended, so no talk close touched that battle.
        Assert.Equal(0, talkCloses.Count);
        AttackAsInitiator(mapEventId);
        // From the request through the attack: no war went out and the relation did not change.
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>());
        Assert.Equal(relationBefore, RelationToFactionLeaderOf(responderPartyId, initiatorPartyId));
        foreach (var instance in Clients.Prepend(Server))
        {
            AssertPlayerBattleMapEvent(instance, mapEventId, initiatorPartyId, responderPartyId);
            AssertPeaceMade(instance, initiatorClanId, responderClanId);
            Assert.True(IsPracticeBattle(instance, mapEventId));
        }
    }

    private void AssertResponderIsAskedWhileInitiatorWaits(EnvironmentInstance responder, string sessionId, string initiatorPartyId,
        string responderPartyId)
    {
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(), s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.PracticeBattle);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(), s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForResponse);
        responder.Call(() =>
        {
            Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
            Assert.Equal(responderPartyId, PlayerPartyInteractionDialogState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.ProposalPending, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal(PlayerPartyInteractionProposal.PracticeBattle, PlayerPartyInteractionDialogState.Proposal);
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.AcceptProposal));
        });
    }

    // Delivers the initiator's waiting state first, and the outcome a second later.
    private static void AssertInitiatorWaitsUntilTheOutcomeArrives(TestNetworkRouter router, EnvironmentInstance initiator, string sessionId,
        string initiatorPartyId, IReadOnlyList<MethodBase> disabledMethods)
    {
        initiator.Call(() =>
        {
            Assert.True(router.DrainReady() > 0);
            Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
            Assert.Equal(initiatorPartyId, PlayerPartyInteractionDialogState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.WaitingForResponse, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal(PlayerPartyInteractionProposal.PracticeBattle, PlayerPartyInteractionDialogState.Proposal);
        }, disabledMethods);
        initiator.Call(() => Assert.True(router.AdvanceBy(TimeSpan.FromSeconds(1)) > 0), disabledMethods);
        AssertTalkEnded(initiator, sessionId);
    }

    // The outcome goes out first, so each client ends the talk before it opens the battle. Returns the battle's id.
    private string AssertOutcomeWasSentBeforeTheBattle()
    {
        Assert.Equal(
            PlayerPartyInteractionOutcomeType.PracticeBattleAccepted,
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single().OutcomeType);
        var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyBattleStarted>().Single();
        var sent = Server.NetworkSentMessages.ToList();
        Assert.True(sent.FindIndex(message => message is NetworkPlayerPartyInteractionEnded) <
                    sent.FindIndex(message => message is NetworkPlayerPartyBattleStarted));
        return started.MapEventId;
    }

    private void AttackAsInitiator(string mapEventId) => Server.Call(() =>
    {
        // It decides whether the attack is hostile.
        EnsureEncounterModel();
        var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
        MapEventHostileActionConsequences.Apply(mapEvent, mapEvent.AttackerSide.LeaderParty, "practice battle test");
    });

    private int RelationToFactionLeaderOf(string otherPartyId, string partyId)
    {
        var relation = 0;
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<PartyBase>(partyId).LeaderHero;
            var otherFactionLeader = Server.GetRegisteredObject<PartyBase>(otherPartyId).MapFaction.Leader;
            Assert.NotNull(Campaign.Current.Models.DiplomacyModel);
            Assert.NotNull(leader);
            Assert.NotNull(otherFactionLeader);
            relation = leader.GetRelation(otherFactionLeader);
        });
        return relation;
    }

    // The options the talk opens with for the player who started it.
    private NetworkPlayerPartyInteractionState InitialStateOf(string initiatorPartyId)
        => Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(state =>
            state.PartyId == initiatorPartyId && state.Phase == PlayerPartyInteractionPhase.InitialOptions);

    // The game itself allows no battle between clan mates.
    [Fact]
    public void PracticeBattle_SameClan_StartsWithTheTwoOnOppositeSides()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignSameClan(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initialState = InitialStateOf(initiatorPartyId);
        Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);
        SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle);
        SubmitOption(client2, initialState.SessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal, MapEventDisabledMethods);
        TestEnvironment.PumpAndFlush();

        var started = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyBattleStarted>());
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(started.MapEventId);
                Assert.Same(mapEvent.AttackerSide, instance.GetRegisteredObject<PartyBase>(initiatorPartyId).MapEventSide);
                Assert.Same(mapEvent.DefenderSide, instance.GetRegisteredObject<PartyBase>(responderPartyId).MapEventSide);
            });
        }
    }

    [Fact]
    public void PracticeBattle_AtWar_IsNotOffered()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        MakePartiesHostile(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = InitialStateOf(initiatorPartyId);
        Assert.DoesNotContain(PlayerPartyInteractionOption.PracticeBattle, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.PracticeBattle, initialState.EnabledOptions);
    }

    // The server sends the reason, so the client's own copy of the setting, on here, doesn't count.
    [Fact]
    public void PracticeBattle_TurnedOffByTheHost_IsShownDisabledWithTheReason()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        WithModOptions(new ModOptionsData(), () => RequestInteraction(client1, initiatorPartyId, responderPartyId));

        var initialState = InitialStateOf(initiatorPartyId);
        Assert.Contains(PlayerPartyInteractionOption.PracticeBattle, initialState.Options);
        client1.Call(() => WithGlobalStrings(() =>
        {
            // Both clients share one static dialogue state, and the responder's arrived last.
            PlayerPartyInteractionDialogState.Apply(initialState);
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PracticeBattle, out var explanation));
            Assert.Equal("The host needs to turn on practice battles.", explanation.ToString());
        }));
    }

    [Fact]
    public void PracticeBattle_TurnedOffDuringTheTalk_EndsTheTalkForBothAtTheAsk()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = InitialStateOf(initiatorPartyId).SessionId;

        WithModOptions(new ModOptionsData(), () =>
            SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.PracticeBattle, MapEventDisabledMethods));

        AssertPracticeBattleUnavailable(sessionId, initiatorPartyId, responderPartyId, client1, client2);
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
        PracticeBattleRefusal Refusal() => StartRefusal(initiatorPartyId, responderPartyId);
        void AssertUnavailableWhile(string reason, Action begin, Action end)
            => AssertRefusedWhile(PracticeBattleRefusal.Unavailable, Refusal, reason, begin, end);
        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.None, Refusal());
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, initiatorPartyId));
            WithModOptions(new ModOptionsData(), () => Assert.Equal(PracticeBattleRefusal.HostOff, Refusal()));

            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            AssertUnavailableWhile("the initiator is protected from attacks",
                () => DefaultMobilePartyAIModelPatches.PreventAttacksUntil(initiator, responder,
                    Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32)),
                () => DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(initiator));
            AssertUnavailableWhile("the responder is in a settlement",
                () => responder.CurrentSettlement = Server.GetRegisteredObject<Settlement>(settlementId),
                () => responder.CurrentSettlement = null);
            AssertUnavailableWhile("the initiator is at sea",
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = true; },
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = false; });
            foreach (var (party, name) in new[] { (initiator, "initiator"), (responder, "responder") })
            {
                WithoutItsHero(party, () => Assert.Equal(PracticeBattleRefusal.Unavailable, Refusal()));
                AssertUnavailableWhile($"the {name} is wounded",
                    () => party.LeaderHero.HitPoints = 1,
                    () => party.LeaderHero.HitPoints = 100);
            }
        });
    }

    [Fact]
    public void PracticeBattle_Eligibility_RefusesAPartyInASiegeCamp_UntilItLeavesIt()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        CreateSyncedSiege(GetMobilePartyId(Server, responderPartyId));

        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, responderPartyId));
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(responderPartyId, initiatorPartyId));
            using (new AllowedThread()) Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty._besiegerCamp = null;
            Assert.Equal(PracticeBattleRefusal.None, StartRefusal(initiatorPartyId, responderPartyId));
        });
    }

    [Fact]
    public void PracticeBattle_Eligibility_RefusesAPartyInAnotherBattle()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        Server.Call(() => Assert.Equal(PracticeBattleRefusal.None, StartRefusal(initiatorPartyId, responderPartyId)));

        CreateServerMapEvent(attackerId: GetMobilePartyId(Server, responderPartyId));

        Server.Call(() => Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, responderPartyId)));
    }

    // Attached parties fight on their leader's side: none of them may be at war with the other side, or start a battle itself.
    [Fact]
    public void PracticeBattle_Eligibility_ChecksTheAttachedPartiesToo()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var aiMemberId = AttachAiFollower(GetMobilePartyId(Server, responderPartyId));
        var (_, playerMemberId) = CreatePlayerHeroParty("PracticeArmyMember");
        FollowLeader(GetMobilePartyId(Server, responderPartyId), playerMemberId);
        var enemyClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        PracticeBattleRefusal Refusal() => StartRefusal(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.None, Refusal());
            var aiMember = Server.GetRegisteredObject<MobileParty>(aiMemberId);
            var playerMember = Server.GetRegisteredObject<MobileParty>(playerMemberId);
            // An army member starts none itself.
            Assert.Equal(PracticeBattleRefusal.Unavailable, Server.Resolve<IPracticeBattleRules>()
                .GetStartRefusal(playerMember.Party, Server.GetRegisteredObject<PartyBase>(initiatorPartyId)));

            var enemyClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyClan, Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MapFaction);
            foreach (var (member, name) in new[] { (aiMember, "AI"), (playerMember, "player") })
            {
                var clan = member.ActualClan;
                void JoinTheEnemy() => member.ActualClan = enemyClan;
                void LeaveTheEnemy() => member.ActualClan = clan;
                AssertRefusedWhile(PracticeBattleRefusal.AtWar, Refusal,
                    $"the responder's {name} member is at war with the initiator", JoinTheEnemy, LeaveTheEnemy);
                AssertRefusedWhile(PracticeBattleRefusal.AtWar, () => StartRefusal(responderPartyId, initiatorPartyId),
                    $"the initiator's {name} member is at war with the responder", JoinTheEnemy, LeaveTheEnemy);
            }
        }, MapEventDisabledMethods);
    }

    // Call inside Server.Call.
    private PracticeBattleRefusal StartRefusal(string initiatorPartyId, string responderPartyId) => Server.Resolve<IPracticeBattleRules>()
        .GetStartRefusal(Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));

    private static void AssertRefusedWhile(PracticeBattleRefusal expected, Func<PracticeBattleRefusal> refusal, string reason,
        Action begin, Action end)
    {
        begin();
        try
        {
            var actual = refusal();
            Assert.True(actual == expected, $"Expected {expected} while {reason}, but got {actual}.");
        }
        finally
        {
            end();
        }
        Assert.True(refusal() == PracticeBattleRefusal.None, $"Still refused once this is over: {reason}.");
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
            var practiceBattleRegistry = Server.Resolve<IPracticeBattleRegistry>();
            var broker = Server.Resolve<IMessageBroker>();
            // The broker holds subscriptions weakly, so this reference keeps it alive until it is removed.
            Action<MessagePayload<PlayerJoinedBattle>> recordMark = payload =>
                markedWhenPublished.Add(practiceBattleRegistry.IsPractice(payload.Who as MapEvent));
            broker.Subscribe(recordMark);
            try
            {
                Assert.NotNull(Server.Resolve<IPracticeBattleService>().Start(
                    Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId)));
            }
            finally
            {
                broker.Unsubscribe(recordMark);
            }
        }, MapEventDisabledMethods);

        Assert.Equal(new[] { true }, markedWhenPublished);
    }

    // As while the player's hero is a prisoner: the party has no leader then.
    private static void WithoutItsHero(MobileParty party, Action check)
    {
        var component = (LordPartyComponent)party.PartyComponent;
        var hero = component._leader;
        component._leader = null;
        try
        {
            check();
        }
        finally
        {
            component._leader = hero;
        }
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
            Assert.Empty(player.InternalMessages.GetMessages<NetworkPlayerPartyBattleStarted>());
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
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyBattleStarted>());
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
            mapEventId = Server.Resolve<IPracticeBattleService>().Start(
                Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));
            Assert.NotNull(mapEventId);
            Server.Resolve<INetwork>().SendAll(
                new NetworkPlayerPartyBattleStarted("practice", initiatorPartyId, responderPartyId, mapEventId));
        }, MapEventDisabledMethods);
        bystander.PumpGameThread();

        // Marked before this player ever asks to help, and neither side holds its party.
        foreach (var instance in new[] { bystander, Server })
        {
            Assert.True(IsPracticeBattle(instance, mapEventId));
            instance.Call(() => Assert.Null(instance.GetRegisteredObject<PartyBase>(bystanderPartyId).MapEventSide));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PracticeMissionOfOnePlayer_IsNotTouchedByTheOrdinaryMissionOfAnother(bool firstClientPractices)
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));
        var practicing = firstClientPractices ? Clients.First() : Clients.Last();
        var other = firstClientPractices ? Clients.Last() : Clients.First();

        EnterMission(practicing, practiceId);
        EnterMission(other, ordinaryId);
        Assert.True(IsInPracticeMission(practicing));
        Assert.False(IsInPracticeMission(other));

        LeaveMission(other, ordinaryId);
        Assert.True(IsInPracticeMission(practicing));

        LeaveMission(practicing, practiceId);
        Assert.False(IsInPracticeMission(practicing));
    }

    [Fact]
    public void PracticeMission_OutlastsTheEndOfAnotherBattle_ButNotTheNextMission()
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));
        var client = Clients.First();

        EnterMission(client, practiceId);
        LeaveMission(client, ordinaryId);
        Assert.True(IsInPracticeMission(client));

        EnterMission(client, ordinaryId);
        Assert.False(IsInPracticeMission(client));
    }

    private static bool IsInPracticeMission(EnvironmentInstance client)
    {
        var isPractice = false;
        client.Call(() => isPractice = client.Resolve<IPracticeBattleRegistry>().IsInPracticeMission);
        return isPractice;
    }

    // A headless client cannot show the map conversation, so this records the session as opened, as a shown talk is.
    private static void MarkTalkOpened(EnvironmentInstance client, string sessionId)
        => client.Call(() => client.Resolve<PlayerPartyInteractionHandler>().MarkTalkOpened(sessionId));

    // That client let go of the opened session and cleared its dialogue.
    private static void AssertTalkEnded(EnvironmentInstance client, string sessionId)
    {
        client.Call(() => Assert.False(client.Resolve<PlayerPartyInteractionHandler>().IsTalkOpen(sessionId)));
        AssertInteractionStateCleared(client);
    }

    // Records, without running it, each client's close of the encounter its ended talk ran in.
    private static MethodCallRecorder RecordTalkCloses()
        => new(AccessTools.Method(typeof(PlayerPartyInteractionHandler), nameof(PlayerPartyInteractionHandler.CloseLocalPlayerPartyEncounter)));

    private List<MethodBase> JoinDisabledMethods => MapEventDisabledMethods
        .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat)))
        .ToList();

    // Two player parties of different clans at peace, neither of them connected.
    private (string InitiatorId, string ResponderId) CreateBattlePlayers(string name)
    {
        var (_, initiatorId) = CreatePlayerHeroParty($"{name}Initiator");
        var (_, responderId) = CreatePlayerHeroParty($"{name}Responder");
        AssignDistinctClans(GetPartyBaseId(Server, initiatorId), GetPartyBaseId(Server, responderId));
        return (initiatorId, responderId);
    }

    private string StartPracticeBattle((string InitiatorId, string ResponderId) players)
    {
        string? mapEventId = null;
        Server.Call(() => mapEventId = Server.Resolve<IPracticeBattleService>().Start(
            Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party,
            Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party), MapEventDisabledMethods);
        TestEnvironment.PumpAndFlush();
        Assert.NotNull(mapEventId);
        return mapEventId!;
    }

    // The same field battle without the practice mark.
    private string StartOrdinaryBattle((string InitiatorId, string ResponderId) players)
    {
        string? mapEventId = null;
        Server.Call(() =>
        {
            var mapEvent = Server.Resolve<IFieldBattleFactory>().Create(Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party,
                Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party, beforeInitialize: null);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);
        TestEnvironment.PumpAndFlush();
        return mapEventId!;
    }

    // Sets the party's side as a walk-in or an approved add does: is it then on that side, and in its roster?
    private (bool OnSide, bool InRoster) JoinDefenders(string mapEventId, string partyId)
    {
        var side = Server.GetRegisteredObject<MapEvent>(mapEventId).DefenderSide;
        var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
        party.MapEventSide = side;
        return (party.MapEventSide == side, side.Parties.Any(mapEventParty => mapEventParty.Party == party));
    }

    // A third player, connected on the first client, who is in no battle yet.
    private string CreateConnectedJoiner()
    {
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);
        return joinerId;
    }

    // An AI party of the leader's clan, attached to the leader in its army.
    private string AttachAiFollower(string leaderId)
    {
        var followerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        Server.Call(() => Server.GetRegisteredObject<MobileParty>(followerId).ActualClan =
            Server.GetRegisteredObject<MobileParty>(leaderId).ActualClan);
        FollowLeader(leaderId, followerId);
        return followerId;
    }

    // The join request a client's Help option sends: does the server accept it?
    private bool RequestJoin(EnvironmentInstance client, string mapEventId, string partyId, BattleSideEnum side)
    {
        var request = new NetworkRequestJoinBattle(Guid.NewGuid().ToString(), mapEventId, GetPartyBaseId(Server, partyId), side);
        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted;
    }

    // Runs the action while the client's player, in the main party, stands before the encountered party. Call it inside client.Call.
    private static void WithEncounter(EnvironmentInstance client, string mainPartyId, string encounteredPartyId, Action action)
    {
        var previousMainParty = Campaign.Current.MainParty;
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        encounter._encounteredParty = client.GetRegisteredObject<MobileParty>(encounteredPartyId).Party;
        Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(mainPartyId);
        Campaign.Current.PlayerEncounter = encounter;
        try
        {
            action();
        }
        finally
        {
            Campaign.Current.PlayerEncounter = null;
            Campaign.Current.MainParty = previousMainParty;
        }
    }
}
