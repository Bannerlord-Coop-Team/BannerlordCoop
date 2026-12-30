using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using HarmonyLib;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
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
    public void PeaceWithDefender_ThenWarWithFellowAttacker_RemovesOriginalAttacker()
    {
        var battle = CreateServerMapEvent();
        var id = battle.MapEventId;
        var (_, allyId) = CreatePlayerHeroParty("Ally");
        JoinServerPartyToSide(id, allyId, BattleSideEnum.Attacker);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "Ally");

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(id);
            var attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var ally = Server.GetRegisteredObject<MobileParty>(allyId);
            foreach (var party in new[] { attacker, defender, ally })
                KingdomTestSetup.PutInNewKingdomAndActivate(party);
            FactionManager.DeclareWar(attacker.MapFaction, defender.MapFaction);
            FactionManager.DeclareWar(ally.MapFaction, defender.MapFaction);
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();

            var missions = Server.Resolve<IMissionManager>();
            Assert.True(ServerBattleModeArbiter.TryClaimMission(id));
            try
            {
                Assert.True(missions.TryEnterMission(client.NetPeer, "Ally", id, out _));
                MakePeaceAction.Apply(attacker.MapFaction, defender.MapFaction);
                Assert.True(Server.Resolve<IBattlePeaceTracker>().MadePeace(mapEvent, attacker.MapFaction, defender.MapFaction));
                Assert.Same(mapEvent, attacker.MapEvent);

                FactionManager.DeclareWar(attacker.MapFaction, ally.MapFaction);

                Assert.Null(attacker.MapEvent);
                Assert.Same(ally.Party, Assert.Single(mapEvent.AttackerSide.Parties).Party);
            }
            finally
            {
                missions.TryLeaveMission(client.NetPeer, "Ally", id, out _);
                ServerBattleModeArbiter.Release(id);
            }
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(BattleState.DefenderVictory)]
    [InlineData(BattleState.AttackerVictory)]
    public void PeaceDuringFieldMission_AwardsRegularPrisonersAndReleasesTheDefeatedHero(BattleState result)
    {
        var battle = CreateServerMapEvent();
        var id = battle.MapEventId;
        var playerWon = result == BattleState.DefenderVictory;
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        string? defenderId = null;
        Server.Call(() =>
        {
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            Assert.True(Server.ObjectManager.TryGetId(defender.LeaderHero, out defenderId));
        });
        RegisterAsPlayerParty("Defender", defenderId!, battle.DefenderPartyId);
        var (_, joinerId) = CreatePlayerHeroParty("Joiner");
        if (playerWon)
            JoinServerPartyToSide(id, joinerId, BattleSideEnum.Defender);
        var client = Clients.First();
        var joiner = Clients.Last();
        TestEnvironment.ConnectRegisteredPlayer(client, "Defender");
        TestEnvironment.ConnectRegisteredPlayer(joiner, "Joiner");

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(id);
            var attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            foreach (var party in new[] { attacker, defender })
            {
                KingdomTestSetup.PutInNewKingdomAndActivate(party);
                var leader = party.LeaderHero;
                leader.Occupation = Occupation.Lord;
                if (!party.MemberRoster.Contains(leader.CharacterObject))
                    party.MemberRoster.AddToCounts(leader.CharacterObject, 1);
                leader.PartyBelongedTo = party;
            }
            KingdomTestSetup.PutInNewKingdomAndActivate(Server.GetRegisteredObject<MobileParty>(joinerId));
            var loser = playerWon ? attacker : defender;
            var hero = loser.LeaderHero;
            loser.MemberRoster.AddToCounts(troop, 1, false, 1);
            var attackingFaction = attacker.MapFaction;
            var defendingFaction = defender.MapFaction;
            FactionManager.DeclareWar(attackingFaction, defendingFaction);
            Assert.True(attackingFaction.IsAtWarWith(defendingFaction));
            EnsureEncounterModel();
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            var missions = Server.Resolve<IMissionManager>();
            var broker = Server.Resolve<IMessageBroker>();
            Assert.True(ServerBattleModeArbiter.TryClaimMission(id));
            try
            {
                Assert.True(missions.TryEnterMission(client.NetPeer, "Defender", id, out _));
                Server.Resolve<IBattleHostRegistry>().Set(id, new BattleHostAssignment("Defender", Array.Empty<string>(), epoch: 1));
                MakePeaceAction.Apply(attackingFaction, defendingFaction);
                Assert.Same(mapEvent, attacker.MapEvent);
                MapEventHostileActionConsequences.Apply(mapEvent, defender.Party, "rejoin");
                Assert.False(attackingFaction.IsAtWarWith(defendingFaction));

                Campaign.Current.Models.BattleRewardModel = new GuaranteedCaptureModel();
                var releases = new List<(PartyBase Captor, EndCaptivityDetail Detail)>();
                if (playerWon)
                {
                    CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this, (prisoner, captor, _, detail, _) =>
                    {
                        if (prisoner == hero) releases.Add((captor, detail));
                    });
                }
                var reservation = Guid.NewGuid();
                if (!playerWon)
                    broker.Publish(joiner.NetPeer, new BattleJoinAccepted(id, "Joiner", reservation));
                Server.SimulateMessage(client.NetPeer, new NetworkBattleResultReady(id, result, 1));
                if (!playerWon)
                {
                    // The last member leaves before the pending join is cancelled and the retained report is applied.
                    Server.SimulateMessage(client.NetPeer, new NetworkMissionLeft("Defender", id));
                    Assert.False(missions.TryGetControllers(id, out _));
                    CampaignEventDispatcher.Instance.OnMapEventContinuityNeedsUpdate(attackingFaction);
                    Assert.Same(mapEvent, attacker.MapEvent);
                    broker.Publish(joiner.NetPeer, new BattleJoinCancelled(id, "Joiner", reservation));
                }

                Assert.True(mapEvent.IsFinalized);
                Assert.False(Server.Resolve<IBattlePeaceTracker>().HasPeace(mapEvent));
                Assert.Null(hero.PartyBelongedToAsPrisoner);
                Assert.False(hero.IsPrisoner);
                if (playerWon)
                {
                    var release = Assert.Single(releases);
                    Assert.Same(defender.Party, release.Captor);
                    Assert.Equal(EndCaptivityDetail.ReleasedAfterPeace, release.Detail);
                    var loot = Assert.Single(Server.InternalMessages.GetMessages<PlayerPrisonersLooted>(),
                        message => message.Player.ControllerId == "Defender");
                    Assert.True(Server.ObjectManager.TryGetHandle(troop, out var handle));
                    Assert.Equal(1, Assert.Single(loot.Prisoners.Data, entry => entry.CharacterId == handle).Number);
                }
                else
                {
                    var release = Assert.Single(Server.InternalMessages.GetMessages<PlayerCaptivityEndedByServer>());
                    Assert.Same(hero, release.PrisonerHero);
                    Assert.Equal(EndCaptivityDetail.ReleasedAfterPeace, release.Detail);
                    Assert.Equal(1, attacker.PrisonRoster.GetTroopCount(troop));
                }
            }
            finally
            {
                CampaignEvents.HeroPrisonerReleased.ClearListeners(this);
                missions.TryLeaveMission(client.NetPeer, "Defender", id, out _);
                ServerBattleModeArbiter.Release(id);
            }
        }, BattleResultDisabledMethods
            .Append(AccessTools.Method(typeof(MobileParty), nameof(MobileParty.TeleportPartyToOutSideOfEncounterRadius))));

        if (!playerWon)
            AssertPlayerPartyRestored(Server, defenderId!, battle.DefenderPartyId);
    }

    // Give the first winner the captures every time, independent of traits and the neutral joiner's contribution.
    private sealed class GuaranteedCaptureModel : DefaultBattleRewardModel
    {
        public override void GetCaptureMemberChancesForWinnerParties(MapEvent endedMapEvent,
            MBReadOnlyList<MapEventParty> winnerParties, out MBList<KeyValuePair<MapEventParty, float>> woundedMemberChances,
            out MBList<KeyValuePair<MapEventParty, float>> healthyMemberChances)
        {
            woundedMemberChances = healthyMemberChances = new() { new(winnerParties[0], 1f) };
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
