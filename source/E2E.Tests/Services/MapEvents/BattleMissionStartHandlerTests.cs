using Common;
using Coop.Api.Messaging;
using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using Coop.Core.Server.Services.Instances;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents;
using HarmonyLib;
using LiteNetLib;
using Missions.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class BattleMissionStartHandlerTests : MapEventTestBase
{
    public BattleMissionStartHandlerTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void AttackMissionStart_JoinerDeclaresWar_BothClientsKeepTheOpposingPlayer()
    {
        var battle = CreateServerMapEvent();
        var (joinerHeroId, joinerId) = CreatePlayerHeroParty("Joiner");
        var defenderHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("Defender", defenderHeroId, battle.DefenderPartyId);
        var attackingClient = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(attackingClient, "Joiner");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "Defender");
        JoinServerPartyToSide(battle.MapEventId, joinerId, BattleSideEnum.Attacker);
        PrepareAttackMission(battle.MapEventId, joinerHeroId);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var attacker = instance.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
                var joiner = instance.GetRegisteredObject<MobileParty>(joinerId);
                var defender = instance.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);

                // The stance key needs distinct faction ids, which the fixture leaves at zero.
                joiner.ActualClan.Id = new MBGUID(1);
                defender.ActualClan.Id = new MBGUID(2);
                attacker.ActualClan.IsBanditFaction = true;
                Assert.True(attacker.MapFaction.IsAtWarWith(joiner.MapFaction));
                Assert.False(joiner.MapFaction.IsAtWarWith(defender.MapFaction));
                Assert.Equal(2, joiner.MapEvent.AttackerSide.Parties.Count);

                new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            });
        }

        Server.Call(() =>
        {
            EnsureEncounterModel();
            Server.GetRegisteredObject<Hero>(defenderHeroId).HitPoints = 100;
        });
        SetClientEncounters(battle.MapEventId, joinerId, battle.DefenderPartyId);

        RequestAttack(attackingClient.NetPeer, battle.MapEventId, joinerId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkRemoveMapEventParty>());
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(battle.MapEventId);
                var joiner = instance.GetRegisteredObject<MobileParty>(joinerId);
                var defender = instance.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
                Assert.True(joiner.MapFaction.IsAtWarWith(defender.MapFaction));
                Assert.Null(instance.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).MapEvent);
                Assert.Same(joiner.Party, Assert.Single(mapEvent.AttackerSide.Parties).Party);
                Assert.Same(defender.Party, Assert.Single(mapEvent.DefenderSide.Parties).Party);
                Assert.Same(mapEvent.AttackerSide, joiner.Party.MapEventSide);
                Assert.Same(mapEvent.DefenderSide, defender.Party.MapEventSide);
            });
        }

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.Same(client.GetRegisteredObject<MapEvent>(battle.MapEventId), PlayerEncounter.Battle);
                var start = Assert.Single(client.InternalMessages.GetMessages<NetworkStartAttackMission>());
                Assert.Equal(battle.MapEventId, start.MapEventId);

                // The queued mission open needs the engine. Without a main party it is rejected before that.
                Campaign.Current.MainParty = null;
            });
            client.PumpGameThread();
        }
    }

    [Fact]
    public void AttackMissionStart_DeclarationEndsBattle_RejectsStartAndReleasesBothClients()
    {
        var battle = CreateServerMapEvent();
        var defenderHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("Defender", defenderHeroId, battle.DefenderPartyId);
        var (allyHeroId, allyId) = CreatePlayerHeroParty("Ally");
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "Defender");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "Ally");
        JoinServerPartyToSide(battle.MapEventId, allyId, BattleSideEnum.Defender);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var attacker = instance.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
                var defender = instance.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
                var ally = instance.GetRegisteredObject<MobileParty>(allyId);
                attacker.ActualClan.Id = new MBGUID(1);
                defender.ActualClan.Id = new MBGUID(2);
                ally.ActualClan.Id = new MBGUID(3);
                attacker.IsActive = true;
                defender.IsActive = true;
                ally.IsActive = true;
                Assert.False(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
                Assert.False(attacker.MapFaction.IsAtWarWith(ally.MapFaction));
                new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            });
        }

        Server.Call(() =>
        {
            EnsureEncounterModel();
            Server.GetRegisteredObject<Hero>(defenderHeroId).HitPoints = 100;
            Server.GetRegisteredObject<Hero>(allyHeroId).HitPoints = 100;
        });
        SetClientEncounters(battle.MapEventId, battle.DefenderPartyId, allyId);

        // Preparing a finalized battle can throw and produce the same rejection reply.
        var reserves = new Mock<IBattleTroopReserveBuilder>();
        using var broker = new MessageBroker();
        using var handler = CreateStartHandler(broker, reserves.Object);
        var request = new NetworkBattleStartRequest(Guid.NewGuid().ToString(), (int)BattleStartMode.Mission,
            battle.MapEventId, battle.DefenderPartyId);
        Server.NetworkSentMessages.Clear();
        Server.Call(() => broker.Publish(Clients.First().NetPeer, request), MapEventDisabledMethods);

        Server.Call(() =>
        {
            var attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var ally = Server.GetRegisteredObject<MobileParty>(allyId);
            Assert.True(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
            Assert.False(attacker.MapFaction.IsAtWarWith(ally.MapFaction));
            Assert.Null(attacker.MapEvent);
            Assert.True(Assert.Single(Server.InternalMessages.GetMessages<MapEventFinalized>()).MapEvent.IsFinalized);
        });
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.False(reply.Accepted);
        Assert.False(ServerBattleModeArbiter.IsClaimed(battle.MapEventId));
        Assert.False(Server.Resolve<IBattleJoinLedger>().HasJoins(battle.MapEventId));
        reserves.Verify(builder => builder.PrepareMissionReserves(It.IsAny<MapEvent>(), It.IsAny<MobileParty>()), Times.Never());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.Null(client.GetRegisteredObject<MobileParty>(battle.DefenderPartyId).MapEvent);
                Assert.Null(client.GetRegisteredObject<MobileParty>(allyId).MapEvent);
                Assert.Null(PlayerEncounter.Current);
            });
        }
    }

    private void SetClientEncounters(string mapEventId, string firstPartyId, string secondPartyId)
    {
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                var partyId = client == Clients.First() ? firstPartyId : secondPartyId;
                Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
                Game.Current.PlayerTroop = MobileParty.MainParty.LeaderHero.CharacterObject;
            });
            EnableHeadlessEncounterFinish(client);
            SetMockPlayerEncounter(client, mapEventId: mapEventId);
        }
    }

    [Fact]
    public void AttackMissionStart_LateWoundedRequesterEntersWithOriginalInitiator()
    {
        var firstClient = Clients.First();
        var secondClient = Clients.Last();
        var (firstHeroId, firstPartyId) = CreatePlayerHeroParty("FirstAttacker");
        var (secondHeroId, secondPartyId) = CreatePlayerHeroParty("SecondAttacker");
        var battle = CreateServerMapEvent(attackerId: firstPartyId);
        TestEnvironment.ConnectRegisteredPlayer(firstClient, "FirstAttacker");
        TestEnvironment.ConnectRegisteredPlayer(secondClient, "SecondAttacker");
        PrepareAttackMission(battle.MapEventId, firstHeroId);

        var firstStart = Assert.Single(RequestAttack(firstClient.NetPeer, battle.MapEventId, firstPartyId));
        Assert.Equal(firstPartyId, firstStart.InitiatingPartyId);

        JoinServerPartyToSide(battle.MapEventId, secondPartyId, BattleSideEnum.Attacker);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(secondPartyId, troopId, 3);
        int hitPoints = 1;
        Server.Call(() => Server.GetRegisteredObject<Hero>(secondHeroId).HitPoints = hitPoints);
        var starts = RequestAttack(secondClient.NetPeer, battle.MapEventId, secondPartyId);
        Assert.Equal(2, starts.Length);
        Assert.All(starts, start => Assert.Equal(firstPartyId, start.InitiatingPartyId));
        var lateStart = Assert.Single(secondClient.InternalMessages.GetMessages<NetworkStartAttackMission>());

        var launcher = new Mock<ICoopFieldBattleLauncher>();
        secondClient.Call(() =>
        {
            var previousParty = Campaign.Current.MainParty;
            var previousTroop = Game.Current.PlayerTroop;
            var previousEncounter = Campaign.Current.PlayerEncounter;
            try
            {
                Campaign.Current.MainParty = secondClient.GetRegisteredObject<MobileParty>(secondPartyId);
                var hero = secondClient.GetRegisteredObject<Hero>(secondHeroId);
                hero.HitPoints = hitPoints;
                Game.Current.PlayerTroop = hero.CharacterObject;
                Campaign.Current.PlayerEncounter = null;
                Assert.True(Hero.MainHero.IsWounded);

                using var handler = new BattleMissionOpenHandler(secondClient.Resolve<IMessageBroker>(),
                    secondClient.ObjectManager, secondClient.Resolve<INetwork>(),
                    secondClient.Resolve<IPlayerEncounterInterface>(), getFieldLauncher: () => launcher.Object);
                secondClient.Resolve<IMessageBroker>().Publish(Server.NetPeer, lateStart);
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                launcher.Verify(l => l.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()), Times.Once());
            }
            finally
            {
                Campaign.Current.MainParty = previousParty;
                Game.Current.PlayerTroop = previousTroop;
                Campaign.Current.PlayerEncounter = previousEncounter;
            }
        });
    }

    // A new mission that reaches nobody gives its claim back.
    [Fact]
    public void AttackMissionStart_NewMissionReachingNobody_GivesItsClaimBack()
    {
        using var handler = CreateStartReachingNobody(out var mapEventId, out var partyIds);

        Assert.Empty(RequestAttack(Clients.First().NetPeer, mapEventId, partyIds[0], accepted: false));

        Assert.False(ServerBattleModeArbiter.IsClaimed(mapEventId));
        AssertModeSet(mapEventId, BattleStartMode.Unclaimed);
        AssertNextStartNamesItsRequester(mapEventId, partyIds[1]);
    }

    // A mission that is already open keeps its claim when a later start reaches nobody.
    [Fact]
    public void AttackMissionStart_OpenMissionReachingNobody_KeepsItsClaim()
    {
        using var handler = CreateStartReachingNobody(out var mapEventId, out var partyIds);
        Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));
        Server.Call(() => Assert.True(Server.Resolve<IMissionManager>().TryEnterMission(
            Clients.Last().NetPeer, "SecondAttacker", mapEventId, out _)));

        Assert.Empty(RequestAttack(Clients.First().NetPeer, mapEventId, partyIds[0]));

        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        AssertModeSet(mapEventId, BattleStartMode.Mission);
        AssertNextStartNamesItsRequester(mapEventId, partyIds[1]);
    }

    // Two players and a start handler in place of the server's own. The first player's connection drops while their start is
    // prepared, so that start reaches nobody.
    private BattleMissionStartHandler CreateStartReachingNobody(out string mapEventId, out string[] partyIds)
    {
        var firstClient = Clients.First();
        var (firstHeroId, firstPartyId) = CreatePlayerHeroParty("FirstAttacker");
        var (secondHeroId, secondPartyId) = CreatePlayerHeroParty("SecondAttacker");
        var battle = CreateServerMapEvent(attackerId: firstPartyId);
        TestEnvironment.ConnectRegisteredPlayer(firstClient, "FirstAttacker");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "SecondAttacker");

        var playerManager = Server.Resolve<IPlayerManager>();
        var reserveBuilder = new Mock<IBattleTroopReserveBuilder>();
        Server.Call(() =>
        {
            Server.GetRegisteredObject<Hero>(firstHeroId).HitPoints = 100;
            Server.GetRegisteredObject<Hero>(secondHeroId).HitPoints = 100;
            var firstParty = Server.GetRegisteredObject<MobileParty>(firstPartyId);
            reserveBuilder.Setup(builder => builder.PrepareMissionReserves(It.IsAny<MapEvent>(), firstParty))
                .Callback(() => playerManager.ClearPeer(firstClient.NetPeer));
        });

        Server.Resolve<BattleMissionStartHandler>().Dispose();
        var handler = CreateStartHandler(Server.Resolve<IMessageBroker>(), reserveBuilder.Object);
        TestEnvironment.SeedMissionScene(battle.MapEventId, new MissionInitializerRecord("e2e_land_battle"));
        mapEventId = battle.MapEventId;
        partyIds = new[] { firstPartyId, secondPartyId };
        return handler;
    }

    private void AssertModeSet(string mapEventId, BattleStartMode expected)
    {
        var mode = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(mapEventId, mode.MapEventId);
        Assert.Equal((int)expected, mode.Mode);
    }

    // The first start that reaches a player names its requester.
    private void AssertNextStartNamesItsRequester(string mapEventId, string partyId)
    {
        JoinServerPartyToSide(mapEventId, partyId, BattleSideEnum.Attacker);
        var start = Assert.Single(RequestAttack(Clients.Last().NetPeer, mapEventId, partyId));
        Assert.Equal(partyId, start.InitiatingPartyId);
    }

    // A connection the player has replaced still resolves to them, but no longer speaks for them.
    [Fact]
    public void AttackMissionStart_FromAReplacedConnection_IsRefused()
    {
        var (heroId, partyId) = CreatePlayerHeroParty("Attacker");
        var battle = CreateServerMapEvent(attackerId: partyId);
        var replaced = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(replaced, "Attacker");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "Attacker");
        Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(replaced.NetPeer, out _));
        PrepareAttackMission(battle.MapEventId, heroId);

        Assert.Empty(RequestAttack(replaced.NetPeer, battle.MapEventId, partyId, accepted: false));

        Assert.False(ServerBattleModeArbiter.IsClaimed(battle.MapEventId));
    }

    // The attack button waits for the reply, also when the battle ended while the request was on its way.
    [Fact]
    public void AttackMissionStart_ForABattleThatIsGone_IsRefused()
    {
        var (heroId, partyId) = CreatePlayerHeroParty("Attacker");
        var battle = CreateServerMapEvent(attackerId: partyId);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "Attacker");
        PrepareAttackMission(battle.MapEventId, heroId);
        Server.Call(() => Assert.True(Server.ObjectManager.Remove(Server.GetRegisteredObject<MapEvent>(battle.MapEventId))));

        Assert.Empty(RequestAttack(client.NetPeer, battle.MapEventId, partyId, accepted: false));

        Assert.False(ServerBattleModeArbiter.IsClaimed(battle.MapEventId));
    }

    [Fact]
    public void AttackMissionStart_LastMissionMemberDisconnectingLetsAnotherPartyInitiate()
    {
        var firstClient = Clients.First();
        var secondClient = Clients.Last();
        var (firstHeroId, firstPartyId) = CreatePlayerHeroParty("FirstAttacker");
        var (secondHeroId, secondPartyId) = CreatePlayerHeroParty("SecondAttacker");
        var battle = CreateServerMapEvent(attackerId: firstPartyId);
        TestEnvironment.ConnectRegisteredPlayer(firstClient, "FirstAttacker");
        TestEnvironment.ConnectRegisteredPlayer(secondClient, "SecondAttacker");
        PrepareAttackMission(battle.MapEventId, firstHeroId);
        Assert.Single(RequestAttack(firstClient.NetPeer, battle.MapEventId, firstPartyId));

        Server.SimulateMessage(firstClient.NetPeer, new NetworkMissionEntered("FirstAttacker", battle.MapEventId, 0));

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().ClearPeer(firstClient.NetPeer);
            Server.SimulateMessage(this, new PlayerDisconnected(firstClient.NetPeer, default));
        }, MapEventDisabledMethods);
        Server.PumpGameThread();
        Assert.False(ServerBattleModeArbiter.IsMissionClaimed(battle.MapEventId));

        JoinServerPartyToSide(battle.MapEventId, secondPartyId, BattleSideEnum.Attacker);
        PrepareAttackMission(battle.MapEventId, secondHeroId);
        var restarted = Assert.Single(RequestAttack(secondClient.NetPeer, battle.MapEventId, secondPartyId));
        Assert.Equal(secondPartyId, restarted.InitiatingPartyId);
    }

    private BattleMissionStartHandler CreateStartHandler(IMessageBroker broker, IBattleTroopReserveBuilder reserveBuilder)
    {
        return new BattleMissionStartHandler(broker, Server.ObjectManager, Server.Resolve<IPlayerManager>(),
            Server.Resolve<INetwork>(), Server.Resolve<IBattleMissionClaim>(), Server.Resolve<IBattleJoinReservations>(),
            Server.Resolve<IMapEventLogger>(), Server.Resolve<IBattleMissionStartBuilder>(),
            reserveBuilder, Server.Resolve<IBattleHostRetentionPolicy>(), Server.Resolve<ISiegeKeepRoster>());
    }

    private void PrepareAttackMission(string mapEventId, string heroId)
    {
        Server.Call(() =>
        {
            Server.GetRegisteredObject<Hero>(heroId).HitPoints = 100;
            TestEnvironment.SeedMissionScene(mapEventId, new MissionInitializerRecord("e2e_land_battle"));
        });
    }

    private NetworkStartAttackMission[] RequestAttack(NetPeer peer, string mapEventId, string partyId, bool accepted = true)
    {
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization)))
            .ToArray();

        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(peer, new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(), (int)BattleStartMode.Mission, mapEventId, partyId)), disabledMethods);

        Assert.Equal(accepted, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        return Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().ToArray();
    }
}
