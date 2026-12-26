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
        bool CanStartFor(string initiatorId, string responderId) => Server.Resolve<IPracticeBattleService>()
            .CanStart(Server.GetRegisteredObject<PartyBase>(initiatorId), Server.GetRegisteredObject<PartyBase>(responderId));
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

            foreach (var party in new[] { initiator, responder })
            {
                WithoutItsHero(party, () => Assert.False(CanStart()));
                party.LeaderHero.HitPoints = 1;
                Assert.False(CanStart());
                party.LeaderHero.HitPoints = 100;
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
            Assert.False(Server.Resolve<IPracticeBattleService>()
                .CanStart(playerMember.Party, Server.GetRegisteredObject<PartyBase>(initiatorPartyId)));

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
