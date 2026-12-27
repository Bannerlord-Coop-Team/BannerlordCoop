using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CampaignBehaviors.AiBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

// Any player who is at war with nobody in a running practice battle can join either side. AI parties from outside, and players
// at war with someone in it, stay out, whichever way they come. Attached parties join with their leader.
public partial class PlayerPartyPracticeTests
{
    [Fact]
    public void PracticeBattle_IsClosedToAiJoins_WhileOrdinaryPlayerBattleIsOpenInItsJoinWindow()
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));

        Server.Call(() =>
        {
            Assert.True(InteractionPatches.IsClosedToAiJoins(Server.GetRegisteredObject<MapEvent>(practiceId)));
            Assert.False(InteractionPatches.IsClosedToAiJoins(Server.GetRegisteredObject<MapEvent>(ordinaryId)));
        });
    }

    // Its players can all have left before the server ends it.
    [Fact]
    public void PracticeBattleWithoutAPlayer_IsStillClosedToAiJoins_WhileAnAiBattleIsOpen()
    {
        var (ordinary, practice) = CreateOrdinaryAndPracticeBattle(Server);

        Server.Call(() =>
        {
            Assert.False(Server.GetRegisteredObject<MapEvent>(practice.MapEventId).ContainsPlayerParty());
            Assert.True(InteractionPatches.IsClosedToAiJoins(Server.GetRegisteredObject<MapEvent>(practice.MapEventId)));
            Assert.False(InteractionPatches.IsClosedToAiJoins(Server.GetRegisteredObject<MapEvent>(ordinary.MapEventId)));
        });
    }

    [Fact]
    public void AiWalkingIn_IsRefusedByPracticeBattle_ButJoinsOrdinaryPlayerBattle()
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));
        var practiceAiId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var ordinaryAiId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            Assert.Equal((false, false), JoinDefenders(practiceId, practiceAiId));
            Assert.Equal((true, true), JoinDefenders(ordinaryId, ordinaryAiId));
        }, JoinDisabledMethods);
    }

    [Fact]
    public void ReinforcementScan_RunsForOrdinaryPlayerBattle_ButNotForPracticeBattle()
    {
        var practiceId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var ordinaryId = StartOrdinaryBattle(CreateBattlePlayers("Ordinary"));

        Assert.Equal(0, CountReinforcementScans(practiceId));
        Assert.Equal(1, CountReinforcementScans(ordinaryId));
    }

    public enum DiplomaticChange
    {
        WarWithAnOutsider,
        PeaceWithAnOutsider,
        WarBetweenTheSides,
    }

    // After a war or peace the server checks the battles again and throws out attackers not at war with the defenders.
    [Theory]
    [InlineData(DiplomaticChange.WarWithAnOutsider)]
    [InlineData(DiplomaticChange.PeaceWithAnOutsider)]
    [InlineData(DiplomaticChange.WarBetweenTheSides)]
    public void DiplomaticChange_LeavesARunningPracticeBattleAlone_ButTakesAnAiPartyOutOfAnOrdinaryBattleWithoutAWar(DiplomaticChange change)
    {
        var practicePlayers = CreateBattlePlayers("Practice");
        var ordinaryPlayers = CreateBattlePlayers("Ordinary");
        var practiceFollowerId = AttachAiFollower(practicePlayers.InitiatorId);
        var ordinaryFollowerId = AttachAiFollower(ordinaryPlayers.InitiatorId);
        var practiceId = StartPracticeBattle(practicePlayers);
        var ordinaryId = StartOrdinaryBattle(ordinaryPlayers);
        var outsiderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            var attackers = Server.GetRegisteredObject<MobileParty>(practicePlayers.InitiatorId).MapFaction;
            var defenders = Server.GetRegisteredObject<MobileParty>(practicePlayers.ResponderId).MapFaction;
            var outsiders = Server.GetRegisteredObject<Clan>(outsiderClanId);
            if (change == DiplomaticChange.PeaceWithAnOutsider) VillageHostileFactionStanceHelper.ApplyWarStance(attackers, outsiders);
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();

            if (change == DiplomaticChange.PeaceWithAnOutsider)
                FactionManager.SetNeutral(attackers, outsiders);
            else
                VillageHostileFactionStanceHelper.ApplyWarStance(attackers, change == DiplomaticChange.WarBetweenTheSides ? defenders : outsiders);
            VillageHostileFactionStanceHelper.ApplyWarStance(
                Server.GetRegisteredObject<MobileParty>(ordinaryPlayers.InitiatorId).MapFaction, outsiders);
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertOnSide(practiceId, BattleSideEnum.Attacker, practicePlayers.InitiatorId, practiceFollowerId);
        AssertOnSide(practiceId, BattleSideEnum.Defender, practicePlayers.ResponderId);
        Assert.True(IsPracticeBattle(Server, practiceId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        AssertOutsideBattle(ordinaryId, ordinaryFollowerId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PeaceBetweenTheSidesAfterAWar_LeavesTheirPracticeBattleAlone_ButFinishesAnOrdinaryBattle(bool practice)
    {
        var players = CreateBattlePlayers("Peace");
        var followerId = AttachAiFollower(players.InitiatorId);
        var mapEventId = practice ? StartPracticeBattle(players) : StartOrdinaryBattle(players);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var attacker = Server.GetRegisteredObject<MobileParty>(players.InitiatorId);
            var defenders = Server.GetRegisteredObject<MobileParty>(players.ResponderId).MapFaction;
            // The game goes through the lords of both clans and the parties they are in, which the test's heroes don't have yet.
            using (new AllowedThread()) attacker.LeaderHero.PartyBelongedTo = attacker;
            if (!attacker.ActualClan.AliveLords.Contains(attacker.LeaderHero)) attacker.ActualClan._aliveLordsCache.Add(attacker.LeaderHero);
            new AiPartyThinkBehavior().RegisterEvents();
            // Runs first on a peace, and would take the attackers out of the ordinary battle before the game can finish it.
            if (practice) new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();

            VillageHostileFactionStanceHelper.ApplyWarStance(attacker.MapFaction, defenders);
            MakePeaceAction.Apply(attacker.MapFaction, defenders);

            Assert.Equal(!practice, mapEvent.DiplomaticallyFinished);
        }, JoinDisabledMethods);
        if (!practice) return;

        TestEnvironment.PumpAndFlush();
        AssertOnSide(mapEventId, BattleSideEnum.Attacker, players.InitiatorId, followerId);
        AssertOnSide(mapEventId, BattleSideEnum.Defender, players.ResponderId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
    }

    // The feature sets no player limit of its own.
    [Fact]
    public void PlayersNotAtWar_JoinEitherSideOfARunningPracticeBattle_Everywhere()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));

        foreach (var (client, name, side) in new[]
        {
            (Clients.First(), "Third", BattleSideEnum.Attacker),
            (Clients.Last(), "Fourth", BattleSideEnum.Defender),
        })
        {
            var (_, partyId) = CreatePlayerHeroParty(name);
            TestEnvironment.ConnectRegisteredPlayer(client, name);

            WithModOptions(new ModOptionsData(), () => Assert.False(RequestJoin(client, mapEventId, partyId, side)));
            Assert.True(RequestJoin(client, mapEventId, partyId, side));

            AssertOnSide(mapEventId, side, partyId);
        }
    }

    // The mark sent with a battle's start is gone for a player who loads the campaign later.
    [Fact]
    public void PlayerWhoEntersTheCampaignLater_IsToldItIsPractice_BeforeTheirJoinIsAnswered()
    {
        var client = Clients.First();
        var joinerId = CreateConnectedJoiner();
        // An ordinary start sends no mark.
        var mapEventId = StartOrdinaryBattle(CreateBattlePlayers("Practice"));
        MarkPracticeBattle(Server, mapEventId);
        Assert.False(IsPracticeBattle(client, mapEventId));

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(client.NetPeer)));
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Defender));

        Assert.True(IsPracticeBattle(client, mapEventId));
        var received = client.InternalMessages.ToList();
        Assert.Single(received, message => message is NetworkPracticeBattleMarked);
        Assert.Single(received, message => message is NetworkJoinBattleReply);
        Assert.True(received.FindIndex(message => message is NetworkPracticeBattleMarked) <
                    received.FindIndex(message => message is NetworkJoinBattleReply));
    }

    [Fact]
    public void PlayerInASiegeCamp_JoinsAPracticeBattleOnlyAfterLeavingIt()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var joinerId = CreateConnectedJoiner();
        CreateSyncedSiege(joinerId);

        Assert.False(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Defender));
        AssertJoinerStayedOut(joinerId, mapEventId);

        Server.Call(() =>
        {
            using (new AllowedThread()) Server.GetRegisteredObject<MobileParty>(joinerId)._besiegerCamp = null;
        });
        Assert.True(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Defender));
    }

    [Fact]
    public void WoundedPlayer_StaysOutOfARunningPracticeBattle_AloneAndInTheArmyOfAPlayerWhoJoins()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var leaderId = CreateConnectedJoiner();
        var (_, woundedId) = CreatePlayerHeroParty("WoundedMember");
        var (_, healthyId) = CreatePlayerHeroParty("HealthyMember");
        var aiFollowerId = AttachAiFollower(leaderId);
        Server.Call(() =>
        {
            var wounded = Server.GetRegisteredObject<MobileParty>(woundedId);
            WithoutItsHero(wounded, () => Assert.Equal((false, false), JoinDefenders(mapEventId, woundedId)));
            wounded.LeaderHero.HitPoints = 1;
            Assert.Equal((false, false), JoinDefenders(mapEventId, woundedId));
        }, JoinDisabledMethods);
        FollowLeader(leaderId, woundedId);
        FollowLeader(leaderId, healthyId);

        Assert.True(RequestJoin(Clients.First(), mapEventId, leaderId, BattleSideEnum.Defender));

        AssertOnSide(mapEventId, BattleSideEnum.Defender, leaderId, aiFollowerId, healthyId);
        AssertOutsideBattle(mapEventId, woundedId);
        Server.Call(() => Assert.Same(Server.GetRegisteredObject<MobileParty>(leaderId),
            Server.GetRegisteredObject<MobileParty>(woundedId).AttachedTo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayerInTheArmyOfAPlayerWhoStarts_FightsAlongEverywhere_UnlessWounded(bool isWounded)
    {
        var players = CreateBattlePlayers("Practice");
        var (_, memberId) = CreatePlayerHeroParty("PracticeArmyMember");
        var aiFollowerId = AttachAiFollower(players.InitiatorId);
        FollowLeader(players.InitiatorId, memberId);
        if (isWounded) Server.Call(() => Server.GetRegisteredObject<MobileParty>(memberId).LeaderHero.HitPoints = 1);

        var mapEventId = StartPracticeBattle(players);

        AssertOnSide(mapEventId, BattleSideEnum.Attacker, players.InitiatorId, aiFollowerId);
        if (isWounded) AssertOutsideBattle(mapEventId, memberId);
        else AssertOnSide(mapEventId, BattleSideEnum.Attacker, memberId);
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() => Assert.Equal(isWounded ? 2 : 3,
                instance.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide.Parties.Count));
        }
    }

    [Theory]
    [InlineData("initiator")]
    [InlineData("responder")]
    [InlineData("AI follower")]
    public void PlayerAtWarWithAnyoneInPracticeBattle_JoinsNeitherSide(string enemy)
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var followerId = AttachAiFollower(initiatorId);
        var followerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() => Server.GetRegisteredObject<MobileParty>(followerId).ActualClan = Server.GetRegisteredObject<Clan>(followerClanId));
        var mapEventId = StartPracticeBattle((initiatorId, responderId));
        var joinerId = CreateConnectedJoinerAtWarWith(enemy switch
        {
            "initiator" => initiatorId,
            "responder" => responderId,
            _ => followerId,
        });

        foreach (var side in new[] { BattleSideEnum.Attacker, BattleSideEnum.Defender })
        {
            Assert.False(RequestJoin(Clients.First(), mapEventId, joinerId, side));
            AssertJoinerStayedOut(joinerId, mapEventId);
        }
    }

    [Fact]
    public void PlayerAtWarAddedByTheServer_IsRefusedByPracticeBattle_ButJoinsOrdinaryBattle()
    {
        var practicePlayers = CreateBattlePlayers("Practice");
        var ordinaryPlayers = CreateBattlePlayers("Ordinary");
        var practiceId = StartPracticeBattle(practicePlayers);
        var ordinaryId = StartOrdinaryBattle(ordinaryPlayers);
        var (_, practiceThirdId) = CreatePlayerHeroParty("PracticeThird");
        var (_, ordinaryThirdId) = CreatePlayerHeroParty("OrdinaryThird");
        PutInClanAtWarWith(practiceThirdId, practicePlayers.InitiatorId);
        PutInClanAtWarWith(ordinaryThirdId, ordinaryPlayers.InitiatorId);

        Server.Call(() =>
        {
            // Some server adds run on the allowed thread, which must not skip the refusal.
            using (new AllowedThread())
            {
                Assert.Equal((false, false), JoinDefenders(practiceId, practiceThirdId));
                Assert.Equal((true, true), JoinDefenders(ordinaryId, ordinaryThirdId));
            }
        }, JoinDisabledMethods);
    }

    [Theory]
    [InlineData("game_menu_join_encounter_help_attackers_on_condition")]
    [InlineData("game_menu_join_encounter_help_defenders_on_condition")]
    public void HelpInPracticeBattle_IsOfferedWithoutAWar_AndSaysWhyWhenItIsDisabled(string helpCondition)
    {
        var client = Clients.First();
        var players = CreateBattlePlayers("Practice");
        var mapEventId = StartPracticeBattle(players);
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        SeedHealth(joinerId);

        Assert.Null(HelpRefusal());
        WithModOptions(new ModOptionsData(), () => Assert.Equal("The host needs to turn on practice battles.", HelpRefusal()));

        var clanId = PutInClanAtWarWith(joinerId, players.ResponderId);
        TestEnvironment.PumpAndFlush();
        // The war itself reaches clients through another message, so it is set here.
        client.Call(() =>
        {
            using (new AllowedThread())
                VillageHostileFactionStanceHelper.ApplyWarStance(client.GetRegisteredObject<Clan>(clanId),
                    client.GetRegisteredObject<MobileParty>(players.ResponderId).ActualClan);
        });
        Assert.Equal("You or your army are at war with someone in this practice battle.", HelpRefusal());

        // Runs the client's real Help condition for the joiner facing the battle.
        string? HelpRefusal()
        {
            string? refusal = null;
            SetMockPlayerEncounter(client, players.InitiatorId);
            client.Call(() => WithMainPartyInEncounter(client, joinerId, () => refusal = ReadHelpRefusal(helpCondition)),
                MapEventDisabledMethods);
            return refusal;
        }
    }

    [Theory]
    [InlineData("join_encounter", 1)]
    [InlineData("town", 0)]
    public void NewHostOptions_RefreshOnlyAnOpenHelpMenu(string openMenuId, int expectedRefreshes)
    {
        var client = Clients.First();
        var players = CreateBattlePlayers("Practice");
        var menu = new Mock<IMenuContextHandler>();
        client.Call(() =>
        {
            MainPartyMenu.Open(client.GetRegisteredObject<MobileParty>(players.InitiatorId), menu.Object);
            Campaign.Current.CurrentMenuContext.GameMenu.StringId = openMenuId;

            client.Resolve<IMessageBroker>().Publish(this, new ModConfigApplied(new ModOptions(new ModOptionsData())));
        });
        client.PumpGameThread();

        menu.Verify(handler => handler.OnMenuRefresh(), Times.Exactly(expectedRefreshes));
    }

    // Help always shows; null means it is enabled. Call it inside client.Call.
    private static string? ReadHelpRefusal(string helpCondition)
    {
        string? refusal = null;
        WithGlobalStrings(() =>
        {
            var (shown, args) = InvokeEncounterMenuCondition(helpCondition);
            Assert.True(shown);
            refusal = args.IsEnabled ? null : args.Tooltip.ToString();
        });
        return refusal;
    }

    [Fact]
    public void BattleRequestsJoiningPracticeBattle_AreRejected_WithItsIdAndWithout()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var mapEventId = StartPracticeBattle((initiatorId, responderId));
        var joinerId = CreateConnectedJoinerAtWarWith(responderId);

        AssertRejected(RequestBattleWith(joinerId, responderId, mapEventId));
        AssertJoinerStayedOut(joinerId, mapEventId);
        AssertJoinReservationReleased();

        AssertRejected(RequestBattleWith(joinerId, responderId, expectedMapEventId: null));
        AssertJoinerStayedOut(joinerId, mapEventId);
    }

    [Fact]
    public void BattleRequestJoiningOrdinaryPlayerBattle_Joins()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Ordinary");
        var mapEventId = StartOrdinaryBattle((initiatorId, responderId));
        var joinerId = CreateConnectedJoinerAtWarWith(responderId);

        var reply = RequestBattleWith(joinerId, responderId, mapEventId);
        Assert.Equal(MapEventCreationOutcome.Created, reply.Outcome);
        Assert.Equal(mapEventId, reply.MapEventId);
        Server.Call(() => Assert.Same(
            Server.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide,
            Server.GetRegisteredObject<MobileParty>(joinerId).Party.MapEventSide));
    }

    [Fact]
    public void PracticePlayerReconnecting_KeepsItsPlaceAndHealthInTheBattle_AndGetsItsOwnBackAfterIt()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "PracticeInitiator");
        var troopId = SeedHealth(initiatorId, responderId);
        var mapEventId = StartPracticeBattle((initiatorId, responderId));
        EnterTheFight(mapEventId, "PracticeInitiator");
        KeepHealthOfTheFight(mapEventId, FindMapEventParty(initiatorId));
        Wound(troopId, initiatorId, responderId);

        // Published while the peer is still bound, so the server's own disconnect handler clears it.
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(client.NetPeer, default)));
        TestEnvironment.PumpAndFlush();
        var disconnected = Assert.Single(Server.InternalMessages.GetMessages<PlayerDisconnectedFromMapEvent>());
        Assert.Equal("PracticeInitiator", disconnected.ControllerId);
        Server.Call(() => Assert.Same(Server.GetRegisteredObject<MapEvent>(mapEventId), disconnected.MapEvent));

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("PracticeInitiator", client.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(client.NetPeer));
        });
        TestEnvironment.PumpAndFlush();
        var reconnected = Assert.Single(Server.InternalMessages.GetMessages<PlayerReconnectedToMapEvent>());
        Assert.Equal("PracticeInitiator", reconnected.ControllerId);
        // The first mark came with the battle's start, so this one is for a client that lost it.
        var mark = Assert.Single(client.InternalMessages.GetMessages<NetworkPracticeBattleMarked>());
        Assert.Equal(mapEventId, mark.MapEventId);

        AssertOnSide(mapEventId, BattleSideEnum.Attacker, initiatorId);
        Assert.All(EnterTheFight(mapEventId, "PracticeInitiator"), health => Assert.Equal(HealthOfTheFight, health));

        LeaveAsLeader(mapEventId, client, "PracticeInitiator");
        AssertHealthEverywhere(Before, troopId, initiatorId, responderId);
    }

    private int CountReinforcementScans(string mapEventId)
    {
        int scans = 0;
        Server.Call(() => ((NearbyPartyReinforcer)Server.Resolve<INearbyPartyReinforcer>()).Reinforce(
            Server.GetRegisteredObject<MapEvent>(mapEventId), (_, _) => scans++, (_, _) => { }), JoinDisabledMethods);
        return scans;
    }

    // A third player on the first client, at war with the responder's clan and at peace with the initiator's.
    private string CreateConnectedJoinerAtWarWith(string responderId)
    {
        var joinerId = CreateConnectedJoiner();
        Clients.First().Resolve<IControllerIdProvider>().SetControllerId(JoinerId);
        PutInClanAtWarWith(joinerId, responderId);
        return joinerId;
    }

    // Moves the party and its leader into a new clan at war with the enemy party's clan.
    private string PutInClanAtWarWith(string partyId, string enemyId)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            var clan = Server.GetRegisteredObject<Clan>(clanId);
            party.LeaderHero.Clan = clan;
            party.ActualClan = clan;
            VillageHostileFactionStanceHelper.ApplyWarStance(clan, Server.GetRegisteredObject<MobileParty>(enemyId).ActualClan);
        });
        return clanId;
    }

    private NetworkMapEventCreated RequestBattleWith(string joinerId, string responderId, string? expectedMapEventId)
    {
        var client = Clients.First();
        var request = new NetworkRequestCreateMapEvent(Guid.NewGuid().ToString(),
            GetPartyBaseId(client, joinerId), GetPartyBaseId(client, responderId), default, expectedMapEventId);
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(request), JoinDisabledMethods);
        Server.PumpGameThread();
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
    }

    private static void AssertRejected(NetworkMapEventCreated reply)
    {
        Assert.Equal(MapEventCreationOutcome.Rejected, reply.Outcome);
        Assert.Null(reply.MapEventId);
    }

    // The one join so far reserved a place in the named battle, and gave it back.
    private void AssertJoinReservationReleased()
    {
        var accepted = Assert.Single(Server.InternalMessages.GetMessages<BattleJoinAccepted>());
        Assert.Equal(accepted.ReservationId, Assert.Single(Server.InternalMessages.GetMessages<BattleJoinCancelled>()).ReservationId);
    }

    private void AssertJoinerStayedOut(string joinerId, string mapEventId)
    {
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventPartyPending>());
        AssertOutsideBattle(mapEventId, joinerId);
    }
}
