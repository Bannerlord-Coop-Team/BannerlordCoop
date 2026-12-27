using Common;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents;
using HarmonyLib;
using LiteNetLib;
using Missions.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class BattleMissionStartHandlerTests : MapEventTestBase
{
    public BattleMissionStartHandlerTests(ITestOutputHelper output) : base(output)
    {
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
        using var broker = new MessageBroker();
        using var handler = CreateStartReachingNobody(broker, out var mapEventId, out var partyIds);

        Assert.Empty(RequestAttack(broker, Clients.First().NetPeer, mapEventId, partyIds[0], accepted: false));

        Assert.False(ServerBattleModeArbiter.IsClaimed(mapEventId));
        AssertModeSet(mapEventId, BattleStartMode.Unclaimed);
        AssertNextStartNamesItsRequester(broker, mapEventId, partyIds[1]);
    }

    // A mission that is already open keeps its claim when a later start reaches nobody.
    [Fact]
    public void AttackMissionStart_OpenMissionReachingNobody_KeepsItsClaim()
    {
        using var broker = new MessageBroker();
        using var handler = CreateStartReachingNobody(broker, out var mapEventId, out var partyIds);
        Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));

        Assert.Empty(RequestAttack(broker, Clients.First().NetPeer, mapEventId, partyIds[0], accepted: true));

        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        AssertModeSet(mapEventId, BattleStartMode.Mission);
        AssertNextStartNamesItsRequester(broker, mapEventId, partyIds[1]);
    }

    // Two players and a start handler on a broker of its own. The first player's connection drops while their start is
    // prepared, so that start reaches nobody.
    private BattleMissionStartHandler CreateStartReachingNobody(IMessageBroker broker, out string mapEventId, out string[] partyIds)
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

        var handler = new BattleMissionStartHandler(broker, Server.ObjectManager, playerManager,
            Server.Resolve<INetwork>(), Server.Resolve<IBattleMissionClaim>(), new BattleJoinReservations(broker),
            Server.Resolve<IMapEventLogger>(),
            Server.Resolve<IBattleMissionStartBuilder>(),
            reserveBuilder.Object, Server.Resolve<IBattleHostRetentionPolicy>(), Server.Resolve<ISiegeKeepRoster>());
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
    private void AssertNextStartNamesItsRequester(IMessageBroker broker, string mapEventId, string partyId)
    {
        JoinServerPartyToSide(mapEventId, partyId, BattleSideEnum.Attacker);
        var start = Assert.Single(RequestAttack(broker, Clients.Last().NetPeer, mapEventId, partyId, accepted: true));
        Assert.Equal(partyId, start.InitiatingPartyId);
    }

    private NetworkStartAttackMission[] RequestAttack(IMessageBroker broker, NetPeer peer, string mapEventId, string partyId,
        bool accepted)
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() => broker.Publish(peer, new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(), (int)BattleStartMode.Mission, mapEventId, partyId)), MapEventDisabledMethods);
        Assert.Equal(accepted, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        return Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().ToArray();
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
