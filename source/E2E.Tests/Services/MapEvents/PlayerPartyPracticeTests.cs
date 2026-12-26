using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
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
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks practice battles between players, from the question to the way out.</summary>
public partial class PlayerPartyPracticeTests : PlayerPartyInteractionTestBase
{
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
        var (initiatorClanId, responderClanId, _) = AssignPeaceTradeLeaders(initiatorPartyId, responderPartyId, responderRulesKingdom: false);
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
            client1.Call(() => Assert.Contains(sessionId, OpenedTalkSessions(client1)));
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
            AssertHostileEncounterMapEvent(instance, mapEventId, initiatorPartyId, responderPartyId);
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
        var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>().Single();
        var sent = Server.NetworkSentMessages.ToList();
        Assert.True(sent.FindIndex(message => message is NetworkPlayerPartyInteractionEnded) <
                    sent.FindIndex(message => message is NetworkPlayerPartyHostileEncounterStarted));
        return started.MapEventId;
    }

    private void AttackAsInitiator(string mapEventId) => Server.Call(() =>
    {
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

        var started = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());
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

    [Fact]
    public void PracticeBattle_TurnedOffByTheHost_IsShownDisabledWithTheReason_AndFollowsTheHostDuringTheTalk()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        WithModOptions(new ModOptionsData(), () =>
        {
            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var initialState = InitialStateOf(initiatorPartyId);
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
            TestEnvironment.PumpAndFlush();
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
        bool CanStart() => CanStartPractice(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.True(CanStart());
            Assert.False(CanStartPractice(initiatorPartyId, initiatorPartyId), "a party against itself");
            WithModOptions(new ModOptionsData { PracticeBattlesEnabled = false }, () => Assert.False(CanStart(), "the host has them turned off"));

            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            AssertRefusedWhile(CanStart, "the initiator is protected from attacks",
                () => DefaultMobilePartyAIModelPatches.PreventAttacksUntil(initiator, responder,
                    Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32)),
                () => DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(initiator));
            AssertRefusedWhile(CanStart, "the responder is in a settlement",
                () => responder.CurrentSettlement = Server.GetRegisteredObject<Settlement>(settlementId),
                () => responder.CurrentSettlement = null);
            AssertRefusedWhile(CanStart, "the initiator is at sea",
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = true; },
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = false; });
            foreach (var (party, name) in new[] { (initiator, "initiator"), (responder, "responder") })
            {
                WithoutItsHero(party, () => Assert.False(CanStart(), $"the {name}'s hero is not in the party"));
                AssertRefusedWhile(CanStart, $"the {name} is wounded",
                    () => party.LeaderHero.HitPoints = 1,
                    () => party.LeaderHero.HitPoints = 100);
            }
        });

        CreateSyncedSiege(GetMobilePartyId(Server, responderPartyId));
        Server.Call(() =>
        {
            Assert.False(CanStart(), "the responder is in a siege camp");
            Assert.False(CanStartPractice(responderPartyId, initiatorPartyId), "the initiator is in a siege camp");
            using (new AllowedThread()) Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty._besiegerCamp = null;
            Assert.True(CanStart());
        });

        CreateServerMapEvent(attackerId: GetMobilePartyId(Server, responderPartyId));
        Server.Call(() => Assert.False(CanStart(), "the responder is in a battle"));
    }

    // Attached parties fight on their leader's side: none of them may be at war with the other side, or start a battle itself.
    [Fact]
    public void PracticeBattle_Eligibility_ChecksTheAttachedPartiesToo()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var aiMemberId = AttachAiFollower(GetMobilePartyId(Server, responderPartyId));
        var (_, playerMemberId) = CreatePlayerHeroParty("PracticeArmyMember");
        var enemyClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        bool CanStart() => CanStartPractice(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.True(CanStart());
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            var aiMember = Server.GetRegisteredObject<MobileParty>(aiMemberId);
            var playerMember = Server.GetRegisteredObject<MobileParty>(playerMemberId);
            playerMember.Army = responder.Army;
            playerMember.AttachedTo = responder;
            Assert.True(CanStart());
            Assert.False(Server.Resolve<IPracticeBattleService>()
                .CanStart(playerMember.Party, Server.GetRegisteredObject<PartyBase>(initiatorPartyId)), "an army member starts it");

            var enemyClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyClan, Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MapFaction);
            foreach (var (member, name) in new[] { (aiMember, "AI"), (playerMember, "player") })
            {
                var clan = member.ActualClan;
                void JoinTheEnemy() => member.ActualClan = enemyClan;
                void LeaveTheEnemy() => member.ActualClan = clan;
                AssertRefusedWhile(CanStart, $"the responder's {name} member is at war with the initiator", JoinTheEnemy, LeaveTheEnemy);
                AssertRefusedWhile(() => CanStartPractice(responderPartyId, initiatorPartyId),
                    $"the initiator's {name} member is at war with the responder", JoinTheEnemy, LeaveTheEnemy);
            }
        }, MapEventDisabledMethods);
    }

    // Call inside Server.Call.
    private bool CanStartPractice(string initiatorPartyId, string responderPartyId) => Server.Resolve<IPracticeBattleService>()
        .CanStart(Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));

    private static void AssertRefusedWhile(Func<bool> canStart, string reason, Action begin, Action end)
    {
        begin();
        try
        {
            Assert.False(canStart(), $"Allowed while {reason}.");
        }
        finally
        {
            end();
        }
        Assert.True(canStart(), $"Still refused once this is over: {reason}.");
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
            mapEventId = Server.Resolve<IPracticeBattleService>().Start(
                Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));
            Assert.NotNull(mapEventId);
            Server.Resolve<INetwork>().SendAll(
                new NetworkPlayerPartyHostileEncounterStarted("practice", initiatorPartyId, responderPartyId, mapEventId));
        }, MapEventDisabledMethods);
        bystander.PumpGameThread();

        // Marked before this player ever asks to help, and neither side holds its party.
        foreach (var instance in new[] { bystander, Server })
        {
            Assert.True(IsPracticeBattle(instance, mapEventId));
            instance.Call(() => Assert.Null(instance.GetRegisteredObject<PartyBase>(bystanderPartyId).MapEventSide));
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
