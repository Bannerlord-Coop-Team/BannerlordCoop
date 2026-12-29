using Coop.Core.Server.Services.Instances;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEventSides.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Verifies party removal when diplomacy changes an active battle.</summary>
public class MapEventDiplomacyTests : MapEventTestBase
{
    public MapEventDiplomacyTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(BattleSideEnum.Attacker, false)]
    [InlineData(BattleSideEnum.Defender, true)]
    public void ServerRemovesParty_ClientsReleasePartyWhileBattleContinues(BattleSideEnum side, bool removeLeader)
    {
        var context = CreateServerMapEvent();
        var reinforcementId = JoinNewServerPartyToSide(context.MapEventId, side);
        var removedId = removeLeader
            ? side == BattleSideEnum.Attacker ? context.AttackerPartyId : context.DefenderPartyId
            : reinforcementId;
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(removedId, out var party));
            Assert.NotNull(party.MapEvent);
            party.Party.MapEventSide = null;
            Assert.Null(party.MapEvent);
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out var mapEvent));
            Assert.False(mapEvent.IsFinalized);
        }, MapEventDisabledMethods);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkRemoveMapEventParty>());
        AssertReleasedOnClients(context.MapEventId, side, removedId);
    }

    [Fact]
    public void ServerRemovesArmyLeader_ClientsReleaseAttachedMember()
    {
        var side = BattleSideEnum.Attacker;
        var context = CreateServerMapEvent();
        var leaderId = JoinNewServerPartyToSide(context.MapEventId, side);
        string? memberId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderId, out var leader));
            var kingdom = GameObjectCreator.CreateInitializedObject<Kingdom>();
            var member = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var army = new Army(kingdom, leader, Army.ArmyTypes.Raider);
            member.Army = army;
            member.AttachedTo = leader;
            Assert.Same(leader.MapEvent, member.MapEvent);
            Assert.True(Server.ObjectManager.TryGetId(member, out memberId));
        }, MapEventDisabledMethods);
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(memberId, out var member));
            leader.Party.MapEventSide = null;
            Assert.Null(leader.MapEvent);
            Assert.Null(member.MapEvent);
            Assert.Same(leader, member.AttachedTo);
        }, MapEventDisabledMethods);

        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkRemoveMapEventParty>().Count());
        AssertReleasedOnClients(context.MapEventId, side, leaderId, memberId!);
    }

    [Fact]
    public void WarBetweenAttackers_BothClientsReleaseTheAttachedPlayerAndKeepTheJoiner()
    {
        var leaderId = CreateServerParty();
        var (_, followerId) = CreatePlayerHeroParty("Follower");
        var (_, joinerId) = CreatePlayerHeroParty("Joiner");
        var followerClient = Clients.First();
        var joinerClient = Clients.Last();
        TestEnvironment.ConnectRegisteredPlayer(followerClient, "Follower");
        TestEnvironment.ConnectRegisteredPlayer(joinerClient, "Joiner");
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            var follower = Server.GetRegisteredObject<MobileParty>(followerId);
            var kingdom = Kingdom.CreateKingdom(Guid.NewGuid().ToString());
            leader.ActualClan.Kingdom = kingdom;
            follower.ActualClan.Kingdom = kingdom;
            follower.Army = new Army(kingdom, leader, Army.ArmyTypes.Raider);
            follower.AttachedTo = leader;
        }, MapEventDisabledMethods);

        var battle = CreateServerMapEvent(attackerId: leaderId);
        JoinServerPartyToSide(battle.MapEventId, joinerId, BattleSideEnum.Attacker);
        SetClientEncounters(battle.MapEventId, followerId, joinerId);
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                var side = client.GetRegisteredObject<MapEvent>(battle.MapEventId).AttackerSide;
                Assert.Same(side, client.GetRegisteredObject<MobileParty>(followerId).MapEventSide);
                Assert.Equal(3, side.Parties.Count);
            });
        }

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            var follower = Server.GetRegisteredObject<MobileParty>(followerId);
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId);
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            joiner.ActualClan.Kingdom = Kingdom.CreateKingdom(Guid.NewGuid().ToString());
            // Bandits are at war with everyone, so only the war between the attackers removes a party.
            defender.ActualClan.IsBanditFaction = true;
            foreach (var party in new[] { leader, follower, joiner, defender })
                party.IsActive = true;
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            Assert.True(leader.MapEvent.CanPartyJoinBattle(leader.Party, BattleSideEnum.Attacker));

            FactionManager.DeclareWar(leader.MapFaction, joiner.MapFaction);

            Assert.True(leader.MapFaction.IsAtWarWith(joiner.MapFaction));
            Assert.Null(leader.MapEvent);
            Assert.Null(follower.MapEvent);
            Assert.Same(leader, follower.AttachedTo);
            Assert.Same(joiner.Party, Assert.Single(joiner.MapEvent.AttackerSide.Parties).Party);
        }, MapEventDisabledMethods);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkRemoveMapEventParty>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        var cancelled = Assert.Single(Server.InternalMessages.GetMessages<BattleJoinCancelled>());
        Assert.Equal(battle.MapEventId, cancelled.InstanceId);
        Assert.Equal("Follower", cancelled.ControllerId);
        AssertReleasedOnClients(battle.MapEventId, BattleSideEnum.Attacker, leaderId, followerId);
        AssertHasPlayerEncounter(followerClient, false);
        joinerClient.Call(() =>
        {
            Assert.Same(joinerClient.GetRegisteredObject<MapEvent>(battle.MapEventId), PlayerEncounter.Battle);
            Assert.Same(MobileParty.MainParty.Party, Assert.Single(PlayerEncounter.Battle.AttackerSide.Parties).Party);
        });
    }

    [Fact]
    public void PeaceDuringFieldMission_KeepsTheAiAttackerForTheDefendersBattleResult()
    {
        using var clock = new MapClockScope();
        var battle = CreateServerMapEvent();
        RegisterAsPlayerParty("Defender", TestEnvironment.CreateRegisteredObject<Hero>(), battle.DefenderPartyId);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "Defender");

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            KingdomTestSetup.PutInNewKingdomAndActivate(attacker);
            KingdomTestSetup.PutInNewKingdomAndActivate(defender);
            FactionManager.DeclareWar(attacker.MapFaction, defender.MapFaction);
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            Assert.True(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
            var participant = Assert.Single(mapEvent.AttackerSide.Parties);
            var missions = Server.Resolve<IMissionManager>();
            Assert.True(ServerBattleModeArbiter.TryClaimMission(battle.MapEventId));
            try
            {
                Assert.True(missions.TryEnterMission(client.NetPeer, "Defender", battle.MapEventId, out _));
                Campaign.Current.MapTimeTracker.Tick(CampaignTime.SecondsInMinute);
                MakePeaceAction.Apply(attacker.MapFaction, defender.MapFaction);

                Assert.False(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
                Assert.Same(participant, Assert.Single(mapEvent.AttackerSide.Parties));
                Assert.Same(mapEvent, attacker.MapEvent);
            }
            finally
            {
                missions.TryLeaveMission(client.NetPeer, "Defender", battle.MapEventId, out _);
                ServerBattleModeArbiter.Release(battle.MapEventId);
            }
        }, MapEventDisabledMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkRemoveMapEventParty>());
        foreach (var instance in Clients)
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(battle.MapEventId);
                var attacker = instance.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
                Assert.Same(attacker.Party, Assert.Single(mapEvent.AttackerSide.Parties).Party);
            });
        }
    }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void ServerMakesPeace_ClientsReleaseDepartingFaction(BattleSideEnum reinforcementSide)
    {
        var context = CreateServerMapEvent();
        var reinforcementId = JoinNewServerPartyToSide(context.MapEventId, reinforcementSide);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(context.AttackerPartyId, out var attacker));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(context.DefenderPartyId, out var defender));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(reinforcementId, out var reinforcement));
            foreach (var participant in new[] { attacker, defender, reinforcement })
            {
                KingdomTestSetup.PutInNewKingdomAndActivate(participant);
            }
            FactionManager.DeclareWar(attacker.MapFaction, defender.MapFaction);
            var opposingParty = reinforcementSide == BattleSideEnum.Attacker ? defender : attacker;
            FactionManager.DeclareWar(reinforcement.MapFaction, opposingParty.MapFaction);
            var ally = reinforcementSide == BattleSideEnum.Attacker ? attacker : defender;
            FactionManager.SetNeutral(reinforcement.MapFaction, ally.MapFaction);
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            Assert.True(attacker.Party.IsActive);
            Assert.True(defender.Party.IsActive);
            Assert.True(reinforcement.Party.IsActive);
            Assert.True(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
            Assert.True(reinforcement.MapFaction.IsAtWarWith(opposingParty.MapFaction));
            Assert.False(mapEvent.ContainsPlayerParty());
            Assert.All(mapEvent.AttackerSide.Parties, entry =>
            {
                Assert.True(entry.Party.IsActive, "attacker side participant inactive");
                Assert.False(entry.Party.MapFaction.IsAtWarWith(attacker.MapFaction), "attacker side contains enemy faction");
            });
            Assert.All(mapEvent.DefenderSide.Parties, entry =>
            {
                Assert.True(entry.Party.IsActive, "defender side participant inactive");
                Assert.True(entry.Party.MapFaction.IsAtWarWith(attacker.MapFaction), "defender side contains neutral faction");
            });
            Assert.True(mapEvent.CanPartyJoinBattle(attacker.Party, BattleSideEnum.Attacker));

            var peacePartner = reinforcementSide == BattleSideEnum.Attacker ? defender : reinforcement;
            MakePeaceAction.Apply(attacker.MapFaction, peacePartner.MapFaction);

            Assert.False(FactionManager.IsAtWarAgainstFaction(attacker.MapFaction, peacePartner.MapFaction));
            Assert.Null(attacker.MapEvent);
            Assert.Equal(reinforcementSide == BattleSideEnum.Defender, mapEvent.IsFinalized);
        }, MapEventDisabledMethods);

        if (reinforcementSide == BattleSideEnum.Attacker)
        {
            AssertReleasedOnClients(context.MapEventId, BattleSideEnum.Attacker, context.AttackerPartyId);
        }
        else
        {
            foreach (var client in Clients)
            {
                client.Call(() =>
                {
                    Assert.False(client.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _));
                    foreach (var partyId in new[] { context.AttackerPartyId, context.DefenderPartyId, reinforcementId })
                    {
                        Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                        Assert.Null(party.MapEvent);
                    }
                });
            }
        }
    }

    private void AssertReleasedOnClients(string mapEventId, BattleSideEnum side, params string[] partyIds)
    {
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
                Assert.NotEmpty(mapEvent.AttackerSide.Parties);
                Assert.NotEmpty(mapEvent.DefenderSide.Parties);
                foreach (var partyId in partyIds)
                {
                    Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                    Assert.Null(party.MapEvent);
                    Assert.DoesNotContain(mapEvent.GetMapEventSide(side).Parties, entry => entry.Party == party.Party);
                }
            });
        }
    }
}
