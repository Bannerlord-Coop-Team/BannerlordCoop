using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

// Any player who is at war with nobody in a running practice battle can join either side. AI parties from outside, and players
// at war with someone in it, stay out, whichever way they come. Attached parties join with their leader.
public partial class PlayerPartyPracticeTests
{
    private const string JoinerId = "Joiner";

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
        var practice = CreateServerMapEvent();
        var ordinary = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);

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

    [Fact]
    public void PracticePlayersAttachedAiParty_JoinsTheBattleWithIt()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var followerId = AttachAiFollower(initiatorId);

        StartPracticeBattle((initiatorId, responderId));

        Server.Call(() =>
        {
            var side = Server.GetRegisteredObject<MobileParty>(initiatorId).Party.MapEventSide;
            var follower = Server.GetRegisteredObject<MobileParty>(followerId).Party;
            Assert.NotNull(side);
            Assert.Same(side, follower.MapEventSide);
            Assert.Contains(side.Parties, party => party.Party == follower);
        });
    }

    // The game checks each battle again after a war, peace or clan change, and throws out attackers not at war with the defenders.
    [Fact]
    public void AttachedAiParty_StaysInPracticeBattleWhenTheGameChecksItAgain_ButLeavesOrdinaryBattleWithoutAWar()
    {
        var practicePlayers = CreateBattlePlayers("Practice");
        var ordinaryPlayers = CreateBattlePlayers("Ordinary");
        var practiceFollowerId = AttachAiFollower(practicePlayers.InitiatorId);
        var ordinaryFollowerId = AttachAiFollower(ordinaryPlayers.InitiatorId);
        var practiceId = StartPracticeBattle(practicePlayers);
        var ordinaryId = StartOrdinaryBattle(ordinaryPlayers);

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(PassesAttackerCheck(client, practiceId, practiceFollowerId));
                Assert.False(PassesAttackerCheck(client, ordinaryId, ordinaryFollowerId));
            });
        }

        Server.Call(() =>
        {
            var practiceFollower = Server.GetRegisteredObject<MobileParty>(practiceFollowerId);
            var ordinaryFollower = Server.GetRegisteredObject<MobileParty>(ordinaryFollowerId);
            var diplomacy = new PartyDiplomaticHandlerCampaignBehavior();
            diplomacy.CheckMapEvents(practiceFollower.MapFaction);
            diplomacy.CheckMapEvents(ordinaryFollower.MapFaction);

            Assert.Same(Server.GetRegisteredObject<MapEvent>(practiceId), practiceFollower.MapEvent);
            Assert.Null(ordinaryFollower.MapEvent);
        }, JoinDisabledMethods);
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

            foreach (var instance in Clients.Append(Server))
                instance.Call(() => Assert.Same(instance.GetRegisteredObject<MapEvent>(mapEventId).GetMapEventSide(side),
                    instance.GetRegisteredObject<MobileParty>(partyId).Party.MapEventSide));
        }
    }

    // The mark sent with a battle's start is gone for a player who loads the campaign later.
    [Fact]
    public void PlayerWhoEntersTheCampaignLater_IsToldItIsPractice_BeforeTheirJoinIsAnswered()
    {
        var client = Clients.First();
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(client, JoinerId);
        // An ordinary start sends no mark.
        var mapEventId = StartOrdinaryBattle(CreateBattlePlayers("Practice"));
        MarkPracticeBattle(Server, mapEventId);
        Assert.False(IsPracticeBattle(client, mapEventId));

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(client.NetPeer)));
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Defender));

        Assert.True(IsPracticeBattle(client, mapEventId));
        var received = client.InternalMessages.ToList();
        Assert.InRange(received.FindIndex(message => message is NetworkPracticeBattleMarked), 0,
            received.FindIndex(message => message is NetworkJoinBattleReply));
    }

    [Fact]
    public void PlayerInASiegeCamp_JoinsAPracticeBattleOnlyAfterLeavingIt()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);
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
        var (_, leaderId) = CreatePlayerHeroParty(JoinerId);
        var (_, woundedId) = CreatePlayerHeroParty("WoundedMember");
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);
        var aiFollowerId = AttachAiFollower(leaderId);
        Server.Call(() =>
        {
            var wounded = Server.GetRegisteredObject<MobileParty>(woundedId);
            WithoutItsHero(wounded, () => Assert.Equal((false, false), JoinDefenders(mapEventId, woundedId)));
            wounded.LeaderHero.HitPoints = 1;
            Assert.Equal((false, false), JoinDefenders(mapEventId, woundedId));

            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            wounded.Army = leader.Army;
            wounded.AttachedTo = leader;
        }, JoinDisabledMethods);

        Assert.True(RequestJoin(Clients.First(), mapEventId, leaderId, BattleSideEnum.Defender));

        Server.Call(() =>
        {
            var defenders = Server.GetRegisteredObject<MapEvent>(mapEventId).DefenderSide;
            var aiFollower = Server.GetRegisteredObject<MobileParty>(aiFollowerId).Party;
            Assert.Same(defenders, aiFollower.MapEventSide);
            Assert.Single(defenders.Parties, party => party.Party == aiFollower);

            var wounded = Server.GetRegisteredObject<MobileParty>(woundedId);
            Assert.DoesNotContain(defenders.Parties, party => party.Party == wounded.Party);
            Assert.Same(Server.GetRegisteredObject<MobileParty>(leaderId), wounded.AttachedTo);
        });
        foreach (var instance in Clients.Append(Server))
            instance.Call(() => Assert.Null(instance.GetRegisteredObject<MobileParty>(woundedId).Party.MapEventSide));
    }

    [Fact]
    public void WoundedPlayerInTheArmyOfAPlayerWhoStarts_StaysOutOfThePracticeBattleEverywhere()
    {
        var players = CreateBattlePlayers("Practice");
        var (_, woundedId) = CreatePlayerHeroParty("WoundedMember");
        var aiFollowerId = AttachAiFollower(players.InitiatorId);
        Server.Call(() =>
        {
            var wounded = Server.GetRegisteredObject<MobileParty>(woundedId);
            var leader = Server.GetRegisteredObject<MobileParty>(players.InitiatorId);
            wounded.LeaderHero.HitPoints = 1;
            wounded.Army = leader.Army;
            wounded.AttachedTo = leader;
        }, JoinDisabledMethods);

        var mapEventId = StartPracticeBattle(players);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var attackers = instance.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide;
                Assert.Same(attackers, instance.GetRegisteredObject<MobileParty>(players.InitiatorId).Party.MapEventSide);
                Assert.Same(attackers, instance.GetRegisteredObject<MobileParty>(aiFollowerId).Party.MapEventSide);
                Assert.Null(instance.GetRegisteredObject<MobileParty>(woundedId).Party.MapEventSide);
                Assert.Equal(2, attackers.Parties.Count);
            });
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
            // Some server adds, such as an army merge, run on the allowed thread, which must not skip the refusal.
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
        Assert.Equal("You are at war with someone in this practice battle.", HelpRefusal());

        // Runs the client's real Help condition for the joiner facing the battle. Help always shows; null means it is enabled.
        string? HelpRefusal()
        {
            string? refusal = null;
            client.Call(() =>
            {
                WithEncounter(client, joinerId, players.InitiatorId, () => WithGlobalStrings(() =>
                {
                    var (shown, args) = InvokeEncounterMenuCondition(helpCondition);
                    Assert.True(shown);
                    refusal = args.IsEnabled ? null : args.Tooltip.ToString();
                }));
            }, MapEventDisabledMethods);
            return refusal;
        }
    }

    [Fact]
    public void BattleRequestsJoiningPracticeBattle_AreRejected_WithItsIdAndWithout()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var mapEventId = StartPracticeBattle((initiatorId, responderId));
        var joinerId = CreateConnectedJoinerAtWarWith(responderId);

        AssertRejected(RequestBattleWith(joinerId, responderId, mapEventId));
        AssertJoinerStayedOut(joinerId, mapEventId);
        // The join reservation made for the named battle is released again.
        var accepted = Assert.Single(Server.InternalMessages.GetMessages<BattleJoinAccepted>());
        Assert.Equal(accepted.ReservationId, Assert.Single(Server.InternalMessages.GetMessages<BattleJoinCancelled>()).ReservationId);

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
    public void PracticePlayerReconnecting_KeepsItsPlaceInTheBattle()
    {
        var (initiatorId, responderId) = CreateBattlePlayers("Practice");
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "PracticeInitiator");
        var mapEventId = StartPracticeBattle((initiatorId, responderId));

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

        foreach (var instance in new[] { Server, client })
        {
            instance.Call(() =>
            {
                var side = instance.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide;
                var initiator = instance.GetRegisteredObject<MobileParty>(initiatorId).Party;
                Assert.Same(side, initiator.MapEventSide);
                Assert.Single(side.Parties, party => party.Party == initiator);
            });
        }
    }

    private List<MethodBase> JoinDisabledMethods => MapEventDisabledMethods
        .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat)))
        .ToList();

    // An AI party of the leader's clan, attached to the leader in its army.
    private string AttachAiFollower(string leaderId)
    {
        var followerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        Server.Call(() => Server.GetRegisteredObject<MobileParty>(followerId).ActualClan =
            Server.GetRegisteredObject<MobileParty>(leaderId).ActualClan);
        FollowLeader(leaderId, followerId);
        return followerId;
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

    private static bool PassesAttackerCheck(EnvironmentInstance instance, string mapEventId, string partyId)
        => instance.GetRegisteredObject<MapEvent>(mapEventId)
            .CanPartyJoinBattle(instance.GetRegisteredObject<MobileParty>(partyId).Party, BattleSideEnum.Attacker);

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
            var mapEvent = MapEventBattleFactory.CreateFieldBattle(Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party,
                Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party, default, beforeInitialize: null);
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
        var client = Clients.First();
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        client.Resolve<IControllerIdProvider>().SetControllerId(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(client, JoinerId);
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

    // The join request a client's Help option sends: does the server accept it?
    private bool RequestJoin(EnvironmentInstance client, string mapEventId, string partyId, BattleSideEnum side)
    {
        var request = new NetworkRequestJoinBattle(Guid.NewGuid().ToString(), mapEventId, GetPartyBaseId(Server, partyId), side);
        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted;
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

    private void AssertJoinerStayedOut(string joinerId, string mapEventId)
    {
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventPartyPending>());
        Server.Call(() =>
        {
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId).Party;
            Assert.Null(joiner.MapEventSide);
            Assert.DoesNotContain(Server.GetRegisteredObject<MapEvent>(mapEventId).InvolvedParties, party => party == joiner);
        });
    }
}
