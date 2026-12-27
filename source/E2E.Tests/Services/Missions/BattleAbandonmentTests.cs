using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using Coop.Core.Server.Services.Time.Messages;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using Missions.Messages;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;
using GameInterface.Tests.Utils;

namespace E2E.Tests.Services.Missions;

/// <summary>BR-017 (Abandoned Battle Resolution): the server destroys the battle instance once no players remain in its
/// mission. These tests cover that teardown and what it leaves open; doc/BattleRequirements.md BR-017 has the full
/// rules.</summary>
public class BattleAbandonmentTests : MissionTestEnvironment
{
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    // What the server's join timeout reads as the time. Only PassTime moves it.
    private DateTime serverTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public BattleAbandonmentTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    private TimeSpan JoinTimeout => Server.Resolve<ServerBattleCompletionHandler>().JoinReservationTimeout;

    [Fact]
    public void HideoutSuccessor_WaitsForItsPhaseSnapshotAfterLoading()
    {
        var (mapEventId, _) = SetupCoopBattle("hideout-host", "hideout-joining");
        var clients = Clients.ToArray();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var battle));
            battle.SetBattleType(MapEvent.BattleTypes.Hideout);
        });
        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal("hideout-host", assignment.HostControllerId);
            Assert.Empty(assignment.SuccessorControllerIds);
        });

        Server.SimulateMessage(clients[1].NetPeer,
            new NetworkRequestBattleHost(mapEventId, "hideout-joining", hideoutStateReady: true));

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal(new[] { "hideout-joining" }, assignment.SuccessorControllerIds);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HideoutWithoutSurvivingHost_FinalizesAndClosesRemainingParticipants(bool instanceEmpty)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("hideout-host", "hideout-loader");
        var clients = Clients.ToArray();
        string[] partyBaseIds = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            mapEvent.SetBattleType(MapEvent.BattleTypes.Hideout);
            partyBaseIds = MapEventPlayerPartyCollector.CollectPartyIds(mapEvent, Server.ObjectManager);
        });
        EnterBattle(clients[0], mapEventId);
        if (!instanceEmpty) EnterBattle(clients[1], mapEventId, missionReady: false);
        AssertHost(Server, mapEventId, "hideout-host");
        Server.Call(() =>
        {
            Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));
            Server.Resolve<IBattleTroopLedger>().SetReserve(mapEventId, "hideout-spent-reserve",
                new[] { new TroopReserveEntry(4250, "hideout-troop", 0) });
        });
        Server.NetworkSentMessages.Clear();

        DepartBattle("hideout-host", mapEventId, wasRetreat: true, isInstanceEmpty: instanceEmpty);

        AssertBattleInstanceDestroyed(mapEventId);
        Server.Call(() =>
        {
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _));
            foreach (var partyId in partyIds)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.Null(party.MapEvent);
            }
        });
        var close = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>());
        Assert.Equal(mapEventId, close.MapEventId);
        Assert.Equal(partyBaseIds.OrderBy(id => id), close.PartyIds.OrderBy(id => id));
    }

    [Fact]
    public void DisconnectAndReconnectToAnUnresolvedMapEvent_RefreshesTheFastForwardLock()
    {
        var (mapEventId, _) = SetupCoopBattle("connected-ctrl", "offline-ctrl");
        var connected = Clients.First();

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("connected-ctrl", connected.NetPeer);
            Assert.True(playerManager.TryGetPlayer("connected-ctrl", out var player));
            Assert.True(playerManager.IsConnected(player));
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerJoinedBattle());
        });

        Assert.Equal(1, Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>().Last().PlayersInMapEvent);

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().ClearPeer(connected.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(connected.NetPeer, default));
        });

        Assert.Equal(0, Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>().Last().PlayersInMapEvent);
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("connected-ctrl", connected.NetPeer);
            Server.Resolve<ITimeControlInterface>().ServerSetTimeControl(TimeControlEnum.Play_2x);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(connected.NetPeer));
        });
        Server.PumpGameThread();

        Assert.Equal(1, Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>().Last().PlayersInMapEvent);
        Server.Call(() => Assert.Equal(TimeControlEnum.Play_1x,
            Server.Resolve<ITimeControlInterface>().GetTimeControl()));
    }

    /// <summary>
    /// The last player DISCONNECTS from an active battle in which casualties were already synced. The battle
    /// instance is destroyed (no host assignment, no reserves, mode released to Unclaimed) while the map
    /// event persists at its last synchronized state: still alive on every instance, BattleState unresolved,
    /// the synced casualties neither restored nor extended, and nothing finalized.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerDisconnects_DestroysBattleInstance_MapEventPersistsAtLastSyncedState()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();

        // Seed the defender party with five identical troops BEFORE any reserve is flattened, so the
        // casualty pipeline below has a known population to hit.
        var troop = Server.CreateRegisteredObject<CharacterObject>("abandonment_troop");
        string defenderPartyId = null;
        string troopId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            var defenderParty = mapEvent.DefenderSide.Parties[0];
            Assert.True(Server.ObjectManager.TryGetId(defenderParty, out defenderPartyId));
            Assert.True(Server.ObjectManager.TryGetId(troop, out troopId));

            defenderParty.Party.MemberRoster.AddToCounts(troop, 5);
            defenderParty.Update();
            Assert.Equal(5, CountAvailable(defenderParty.Troops, troop));
        });

        EnterBattle(clients[0], mapEventId); // ctrl-A first mission-ready -> host
        EnterBattle(clients[1], mapEventId); // ctrl-B -> successor
        AssertHost(Server, mapEventId, "ctrl-A", "ctrl-B");

        // The server granted the live mission (BR-001): the event is claimed for the Mission mode.
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        // Mid-battle casualties synced through the real casualty pipeline: two killed, one wounded. This is
        // the "last synchronized battle state" the abandoned map event must retain.
        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkRequestBattleCasualty(defenderPartyId, troopId, wounded: false));
            broker.Publish(this, new NetworkRequestBattleCasualty(defenderPartyId, troopId, wounded: false));
            broker.Publish(this, new NetworkRequestBattleCasualty(defenderPartyId, troopId, wounded: true));

            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.Equal(2, CountAvailable(mapEvent.DefenderSide.Parties[0].Troops, troop));
        });

        Server.NetworkSentMessages.Clear();

        // The host drops (disconnect, not retreat) -> migration promotes ctrl-B; then the promoted host
        // drops too, emptying the instance.
        DepartBattle("ctrl-A", mapEventId, wasRetreat: false, isInstanceEmpty: false);
        DepartBattle("ctrl-B", mapEventId, wasRetreat: false, isInstanceEmpty: true);

        AssertBattleInstanceDestroyed(mapEventId);

        // The map event PERSISTS at the last synchronized state: alive everywhere, unresolved, casualties
        // retained exactly (nothing restored by the teardown, nothing resolved after it).
        AssertMapEventPersistsUnresolved(mapEventId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.Equal(2, CountAvailable(mapEvent.DefenderSide.Parties[0].Troops, troop));
        });
    }

    /// <summary>
    /// The server observes the instance become empty on a NON-host departure — e.g. the host's own departure
    /// was lost, so the successor's leave is the one that empties the instance. BR-017 keys on "no players
    /// remain", not on who the last leaver was: the battle instance must still be destroyed in full (host
    /// assignment removed and reserves forgotten, not just the mode release).
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void LastNonHostPlayerDeparts_InstanceEmpty_StillDestroysBattleInstance()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        EnterBattle(clients[0], mapEventId); // ctrl-A -> host
        EnterBattle(clients[1], mapEventId); // ctrl-B -> successor
        AssertHost(Server, mapEventId, "ctrl-A", "ctrl-B");

        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        // Seed a reserve keyed by a party neither controller owns, so only a whole-battle forget
        // (ForgetMapEvent) can clear it — per-controller cleanup would leave it behind.
        Server.Call(() => Server.Resolve<IBattleTroopLedger>()
            .SetReserve(mapEventId, "abandoned-reserve-party", new[] { new TroopReserveEntry(4242, "char-y", 0) }));

        Server.NetworkSentMessages.Clear();

        // Only the successor's departure reaches the server, and it empties the instance (the host's own
        // departure never arrived).
        DepartBattle("ctrl-B", mapEventId, wasRetreat: false, isInstanceEmpty: true);

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// The last player RETREATS (graceful leave) with the map event still unresolved: same destruction of
    /// the battle instance, same persistence of the unresolved map event (BR-054 hands off to BR-017).
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerRetreats_DestroysBattleInstance_MapEventPersists()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();

        // Only ctrl-A ever becomes mission-ready (ctrl-B's party is in the event, but the player never
        // enters the mission), so ctrl-A's retreat empties the instance.
        EnterBattle(clients[0], mapEventId);
        AssertHost(Server, mapEventId, "ctrl-A");

        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));
        Server.Call(() => Server.Resolve<IBattleTroopLedger>()
            .SetReserve(mapEventId, "retreat-reserve-party", new[] { new TroopReserveEntry(4243, "char-z", 0) }));

        Server.NetworkSentMessages.Clear();

        DepartBattle("ctrl-A", mapEventId, wasRetreat: true, isInstanceEmpty: true);

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: the last player leaves while a teammate the server already accepted is still loading. Player simulation stays
    /// refused until the teammate runs out of time, or it would run while the teammate fights in the mission.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeaves_WhileATeammateLoads_RefusesSimulationUntilTheirJoinExpires()
    {
        var mapEventId = AbandonWhileTeammateLoads();
        AssertMissionKeepsTheBattle(mapEventId);

        PassTime(JoinTimeout - OneSecond);
        AssertMissionKeepsTheBattle(mapEventId);

        PassTime(OneSecond);
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>#2987: the teammate still loading loses their connection, so nobody can get into the mission any more.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateDisconnectsWhileLoading_AfterTheLastPlayerLeft_FreesTheBattle()
    {
        var mapEventId = AbandonWhileTeammateLoads();
        AssertMissionKeepsTheBattle(mapEventId);

        Disconnect(Clients.ElementAt(1));

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: the server can send a player into the same mission twice. When the first join runs out while the second still
    /// counts, the player may be loading, so the battle waits for the second. A late refusal of the first changes nothing.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void AnOlderJoinExpires_WhileANewerOneCounts_KeepsTheBattle()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var playerA = Clients.First().NetPeer;
        var third = Clients.Last();
        Server.SimulateMessage(playerA, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        PassTime(JoinTimeout / 2);

        var thirdPartyId = JoinBattleFromTheMenu(third, "ctrl-C", mapEventId);
        AssertPlayersSentIn(3, () => RequestMissionStart(third, mapEventId, thirdPartyId));
        Server.SimulateMessage(third.NetPeer, new NetworkMissionEntered("ctrl-C", mapEventId, 0));
        Server.SimulateMessage(third.NetPeer, new NetworkMissionLeft("ctrl-C", mapEventId));
        Server.SimulateMessage(playerA, new NetworkMissionLeft("ctrl-A", mapEventId));
        AssertMissionKeepsTheBattle(mapEventId);

        PassTime(JoinTimeout / 2);
        AssertMissionKeepsTheBattle(mapEventId);

        RefuseToOpen(Clients.ElementAt(1), mapEventId);
        AssertMissionKeepsTheBattle(mapEventId);

        PassTime(JoinTimeout / 2);
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>#2987: the teammate who finishes loading after everyone left keeps the battle until they leave too.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateEntersAfterTheLastPlayerLeft_RefusesSimulationUntilTheyLeave()
    {
        var mapEventId = AbandonWhileTeammateLoads();
        var teammate = Clients.ElementAt(1);

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a teammate who gets in after their join expired, as after a long campaign load, takes the battle back until
    /// they leave.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateEntersAfterTheirJoinExpired_RefusesSimulationUntilTheyLeave()
    {
        var mapEventId = AbandonWhileTeammateLoads();
        var teammate = Clients.ElementAt(1);
        PassTime(JoinTimeout);
        AssertBattleInstanceDestroyed(mapEventId);
        Server.NetworkSentMessages.Clear();

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(mapEventId, modeChange.MapEventId);
        Assert.Equal((int)BattleStartMode.Mission, modeChange.Mode);
        Server.NetworkSentMessages.Clear();
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>#2987: a peace takes the last player out of the battle, which frees it. They may be in the mission already or
    /// still get in.</summary>
    [Theory]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    [InlineData(true)]
    [InlineData(false)]
    public void PeaceTakesTheLastPlayerOut_FreesTheBattle(bool entersFirst)
    {
        var mapEventId = AbandonWhileTwoPlayersLoad(out var thirdPartyId);
        Disconnect(Clients.ElementAt(1));
        if (entersFirst)
            Server.SimulateMessage(Clients.Last().NetPeer, new NetworkMissionEntered("ctrl-C", mapEventId, 0));
        AssertMissionKeepsTheBattle(mapEventId);

        TakeOutByPeace(thirdPartyId);
        AssertBattleInstanceDestroyed(mapEventId);

        if (!entersFirst)
            Server.SimulateMessage(Clients.Last().NetPeer, new NetworkMissionEntered("ctrl-C", mapEventId, 0));
        AssertInMission("ctrl-C", mapEventId);
        AssertBattleInstanceDestroyed(mapEventId);
    }

    /// <summary>#2987: a player whom a peace took out of the battle gets into the mission beside a teammate. They don't keep the
    /// battle once the teammate is gone, whether that one dropped out or got in and left.</summary>
    [Theory]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayerTakenOutByAPeaceGetsIn_DoesNotKeepTheBattle(bool teammateGetsIn)
    {
        var mapEventId = AbandonWhileTwoPlayersLoad(out var thirdPartyId);
        var teammate = Clients.ElementAt(1);
        TakeOutByPeace(thirdPartyId);
        Server.SimulateMessage(Clients.Last().NetPeer, new NetworkMissionEntered("ctrl-C", mapEventId, 0));
        AssertMissionKeepsTheBattle(mapEventId);

        if (teammateGetsIn)
        {
            Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
            AssertMissionKeepsTheBattle(mapEventId);
            Server.SimulateMessage(teammate.NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));
        }
        else
        {
            Disconnect(teammate);
        }

        AssertInMission("ctrl-C", mapEventId);
        AssertBattleInstanceDestroyed(mapEventId);
    }

    /// <summary>#2987: a player simulation started after the join expired keeps the battle, also when the teammate still gets
    /// into the mission and leaves it again.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateEntersAfterTheirJoinExpired_WhileASimulationRuns_TheSimulationKeepsTheBattle()
    {
        var mapEventId = AbandonWhileTeammateLoads();
        var teammate = Clients.ElementAt(1);
        PassTime(JoinTimeout);
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimSimulation(mapEventId)));
        Server.NetworkSentMessages.Clear();

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        AssertInMission("ctrl-B", mapEventId);
        AssertSimulationKeepsTheBattle(mapEventId);

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));
        AssertSimulationKeepsTheBattle(mapEventId);
    }

    /// <summary>
    /// #2987: when none of the players the server sent into the mission can open it, nobody is left to leave it, so the
    /// last refusal frees the battle.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void NobodyCanOpenTheMission_FreesTheBattle()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var clients = Clients.ToArray();

        RefuseToOpen(clients[0], mapEventId);
        AssertMissionKeepsTheBattle(mapEventId);

        RefuseToOpen(clients[1], mapEventId);
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: the server can send a player into the same mission twice. A refusal doesn't say which start it answers, so the
    /// battle waits until both run out: the player may still load the other one.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateCannotOpenOneOfTwoStarts_KeepsTheBattleUntilBothRunOut()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var clients = Clients.ToArray();
        var thirdPartyId = JoinBattleFromTheMenu(clients[2], "ctrl-C", mapEventId);
        AssertPlayersSentIn(3, () => RequestMissionStart(clients[2], mapEventId, thirdPartyId));

        RefuseToOpen(clients[0], mapEventId);
        RefuseToOpen(clients[1], mapEventId);
        RefuseToOpen(clients[2], mapEventId);
        AssertMissionKeepsTheBattle(mapEventId);

        PassTime(JoinTimeout);
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>#2987: a teammate who can't open the mission doesn't free the battle while the other player fights in it.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateCannotOpenTheMission_WhileTheOtherPlayerFights_KeepsTheBattle()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var clients = Clients.ToArray();
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionEntered("ctrl-A", mapEventId, 0));

        RefuseToOpen(clients[1], mapEventId);
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a teammate who only joined the battle and stands in the encounter menu isn't loading into the mission, so the
    /// last player leaving frees the battle at once.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeaves_WhileATeammateStandsInTheMenu_FreesTheBattle()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        EnterBattle(Clients.First(), mapEventId);
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));
        JoinBattleFromTheMenu(Clients.Last(), "ctrl-C", mapEventId);
        Server.NetworkSentMessages.Clear();

        DepartBattle("ctrl-A", mapEventId, wasRetreat: true, isInstanceEmpty: true);

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a third player opens the running battle while a wounded one is back in the menu. The wounded player can't go
    /// along, so they get no start and the battle doesn't wait for them.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeaves_WhileAWoundedTeammateStandsInTheMenu_FreesTheBattle()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var clients = Clients.ToArray();
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("ctrl-B", out var playerB));
            var heroB = Server.GetRegisteredObject<Hero>(playerB.HeroId);
            heroB.HitPoints = 1;
            Assert.True(heroB.IsWounded);
        }, MapEventDisabledMethods);
        Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));

        var thirdPartyId = JoinBattleFromTheMenu(clients[2], "ctrl-C", mapEventId);
        clients[1].InternalMessages.Clear();
        AssertPlayersSentIn(2, () => RequestMissionStart(clients[2], mapEventId, thirdPartyId));
        Assert.Empty(clients[1].InternalMessages.GetMessages<NetworkStartAttackMission>());

        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(clients[2].NetPeer, new NetworkMissionEntered("ctrl-C", mapEventId, 0));
        Server.SimulateMessage(clients[2].NetPeer, new NetworkMissionLeft("ctrl-C", mapEventId));
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// After abandonment the map event remains available for resolution at the players' discretion:
    /// (a) BR-003's exclusion RESET — a player-simulation claim for the same event is accepted; and
    /// (b) re-engagement — a later Mission claim is accepted and a NEW battle mission elects a fresh host
    /// at a HIGHER epoch than any earlier hosting generation (BR-002/BR-054/BR-102).
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void AbandonedBattle_ReopensForSimulation_AndFreshMissionElection()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        EnterBattle(clients[0], mapEventId); // ctrl-A -> host (epoch 1)
        EnterBattle(clients[1], mapEventId); // ctrl-B -> successor
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        // The host drops -> ctrl-B is promoted, opening a later hosting generation. Capture the highest
        // epoch the abandoned battle reached; the re-election below must exceed it.
        DepartBattle("ctrl-A", mapEventId);
        int abandonedEpoch = 0;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var promoted));
            abandonedEpoch = promoted.Epoch;
        });
        Assert.True(abandonedEpoch > 0);

        // The promoted host drops too: the instance is empty, the battle instance is destroyed.
        DepartBattle("ctrl-B", mapEventId, wasRetreat: false, isInstanceEmpty: true);
        AssertBattleInstanceDestroyed(mapEventId);

        // (a) BR-003 reset: with the instance destroyed, player simulation for this event is available again.
        Server.Call(() =>
        {
            Assert.True(ServerBattleModeArbiter.TryClaimSimulation(mapEventId),
                "player simulation should be claimable after the battle instance was destroyed");
            ServerBattleModeArbiter.Release(mapEventId);
        });

        // (b) Re-engagement: a new Mission claim is accepted, and the new battle mission elects a fresh
        // host at a strictly higher epoch than the abandoned battle ever issued.
        Server.Call(() =>
        {
            Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId),
                "a new battle mission should be claimable after the battle instance was destroyed");
        });

        EnterBattle(clients[0], mapEventId); // re-engage -> fresh election
        AssertHost(Server, mapEventId, "ctrl-A");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-A");

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var reElected));
            Assert.True(reElected.Epoch > abandonedEpoch,
                $"re-election epoch {reElected.Epoch} should exceed the abandoned battle's last epoch {abandonedEpoch}");

            // Static-arbiter hygiene: release the claim this test opened.
            ServerBattleModeArbiter.Release(mapEventId);
        });
    }

    /// <summary>
    /// A duplicate empty-instance departure (re-delivered leave, or a leave racing a disconnect) is harmless:
    /// the teardown is idempotent, the mode release/broadcast happens exactly once, and the map event is
    /// still alive and unresolved afterwards.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void DuplicateEmptyDeparture_TeardownIsIdempotent()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        EnterBattle(clients[0], mapEventId);
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        Server.NetworkSentMessages.Clear();

        DepartBattle("ctrl-A", mapEventId, wasRetreat: true, isInstanceEmpty: true);
        DepartBattle("ctrl-A", mapEventId, wasRetreat: true, isInstanceEmpty: true); // duplicate

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// The full membership-driven path: battle members announce entry/leave through the real relay
    /// membership messages (<see cref="NetworkMissionEntered"/>/<see cref="NetworkMissionLeft"/>, instance id
    /// = map event id, as <c>BattleInstanceLifecycle</c> announces them). When the last member leaves, the
    /// server's mission-instance record itself is pruned — "destroy the battle instance" includes the
    /// membership/relay record, which previously leaked per battle — and the same departure drives the
    /// battle teardown (assignment + reserves + mode).
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void MembershipDrivenAbandonment_PrunesInstanceRecord_AndTearsDownBattle()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("ctrl-A", clients[0].NetPeer);
            playerManager.BindRegisteredPeer("ctrl-B", clients[1].NetPeer);
        });
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        // Both members announce entry into the battle's mission instance over the relay.
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out var controllers));
            Assert.Equal(2, controllers.Count);
        });

        // Both leave; the second leave empties the instance and must destroy it — including pruning the
        // server's membership record for the instance.
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));

        Server.Call(() =>
        {
            Assert.False(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out _),
                "the empty mission-instance record should be pruned when its last member leaves");
        });
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);

        // The disconnect path prunes too: a member re-enters (recreating the record), then drops ungracefully.
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.Call(() =>
        {
            var missionManager = Server.Resolve<IMissionManager>();
            Assert.True(missionManager.TryGetControllers(mapEventId, out _));

            var departure = Assert.Single(missionManager.HandleDisconnect(clients[0].NetPeer));
            Assert.Equal("ctrl-A", departure.ControllerId);
            Assert.Equal(mapEventId, departure.InstanceId);
            Assert.Empty(departure.RemainingMembers);

            Assert.False(missionManager.TryGetControllers(mapEventId, out _),
                "the empty mission-instance record should be pruned when its last member disconnects");
        });
    }

    /// <summary>
    /// A member is still LOADING (entered, not yet mission-ready) when the elected host DISCONNECTS with no
    /// mission-ready successor. The instance is NOT empty, so this is not an abandonment (BR-017): the departed
    /// host must stay ABSENT-marked so that the still-loading player, once it becomes the eventual first-ready
    /// host, inherits the disconnected host's party into its reserve scope. (The reserves themselves are still
    /// re-flattened — with no surviving ready client nothing persists on the field — but the absent bookkeeping
    /// must survive, which is exactly what the no-successors branch was clearing.)
    /// <para>
    /// PRE-FIX FAILURE MECHANISM: the no-successors host-departure branch ran <c>ClearBattleRecords</c> even
    /// though the instance was not empty, dropping the disconnected host's absent marker. When the loading
    /// player is then elected host, the reserve build resolves the disconnected host's (attacker-side) party to
    /// that still-registered — and no-longer-absent — host, not to the new host, so the grant omits it: the new
    /// host's feeds never carry the disconnected host's MapEventParty id and the final <c>Assert.Contains</c>
    /// fails. Keeping the absent marker (skipping <c>ClearBattleRecords</c> unless the instance is truly empty)
    /// makes the party fall to the eventual host.
    /// </para>
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void HostDisconnectsWithNoReadySuccessor_WhilePlayerStillLoading_KeepsDepartedHostAbsentForEventualHost()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("host-ctrl", "loader-ctrl");
        var clients = Clients.ToArray();

        EnterBattle(clients[0], mapEventId);                      // host-ctrl -> host (mission-ready)
        EnterBattle(clients[1], mapEventId, missionReady: false); // loader-ctrl entered but still loading
        AssertHost(Server, mapEventId, "host-ctrl");              // no successor — the loader is not ready

        var hostPartyMep = GetMapEventPartyId(mapEventId, partyIds[0]);

        Server.NetworkSentMessages.Clear();

        // The elected host disconnects; no ready successor exists, but the loader is still in the instance.
        DepartBattle("host-ctrl", mapEventId, wasRetreat: false, isInstanceEmpty: false);

        // The now-hostless assignment is removed, but the battle is NOT announced torn down — no Unclaimed mode
        // is broadcast (that happens only on an observed-empty instance).
        Server.Call(() => Assert.False(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out _),
            "the departed host's now-hostless assignment should be removed"));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());

        // The still-loading player becomes ready: it is elected as the eventual (fresh) host and must inherit
        // the disconnected host's party — the departed host stayed absent, so its (attacker-side) party falls to
        // the new host's reserve scope rather than resolving back to the still-registered departed host.
        var loader = clients[1];
        int loaderBaseline = loader.InternalMessages.GetMessages<NetworkBattleTroopReserve>()
            .Count(message => message.MapEventId == mapEventId);
        MakeMissionReady(loader, mapEventId);
        AssertHost(Server, mapEventId, "loader-ctrl");

        var grantedParties = loader.InternalMessages.GetMessages<NetworkBattleTroopReserve>()
            .Where(message => message.MapEventId == mapEventId)
            .Skip(loaderBaseline)
            .SelectMany(feed => feed.Parties)
            .Select(party => party.PartyId);
        Assert.Contains(hostPartyMep, grantedParties);
    }

    // ctrl-A opens the mission, the server accepts ctrl-B into it, and ctrl-A retreats before ctrl-B has loaded.
    private string AbandonWhileTeammateLoads()
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var playerA = Clients.First().NetPeer;
        Server.SimulateMessage(playerA, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.SimulateMessage(playerA, new NetworkMissionLeft("ctrl-A", mapEventId));
        return mapEventId;
    }

    // As AbandonWhileTeammateLoads, with ctrl-C loading beside ctrl-B.
    private string AbandonWhileTwoPlayersLoad(out string thirdPartyId)
    {
        var mapEventId = SendBothPlayersIntoTheMission();
        var playerA = Clients.First().NetPeer;
        var third = Clients.Last();
        var partyId = JoinBattleFromTheMenu(third, "ctrl-C", mapEventId);
        AssertPlayersSentIn(3, () => RequestMissionStart(third, mapEventId, partyId));
        Server.SimulateMessage(playerA, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.SimulateMessage(playerA, new NetworkMissionLeft("ctrl-A", mapEventId));
        thirdPartyId = partyId;
        return mapEventId;
    }

    private void TakeOutByPeace(string partyId)
    {
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
            var battle = party.MapEvent;
            party.MapEventSide = null;
            Server.Resolve<IMessageBroker>().Publish(this, new PartyLeftBattleByDiplomacy(battle, party));
        }, MapEventDisabledMethods);
        Server.PumpGameThread();
    }

    private void AssertInMission(string controllerId, string mapEventId)
    {
        Assert.True(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out var members));
        Assert.Contains(controllerId, members);
    }

    // ctrl-A attacks and the server sends ctrl-A and ctrl-B into the mission. Neither has opened it yet.
    private string SendBothPlayersIntoTheMission()
    {
        Server.Resolve<ServerBattleCompletionHandler>().UtcNow = () => serverTime;
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        ConnectPlayerWithTroops(clients[0], "ctrl-A", partyIds[0]);
        ConnectPlayerWithTroops(clients[1], "ctrl-B", partyIds[1]);

        AssertPlayersSentIn(2, () => RequestMissionStart(clients[0], mapEventId, partyIds[0]));
        return mapEventId;
    }

    private void AssertPlayersSentIn(int expected, Action requestStart)
    {
        Server.NetworkSentMessages.Clear();
        requestStart();
        Assert.Equal(expected, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        Server.NetworkSentMessages.Clear();
    }

    // A new player joins the attackers and stays in the encounter menu. Returns their party id.
    private string JoinBattleFromTheMenu(EnvironmentInstance client, string controllerId, string mapEventId)
    {
        var partyId = CreateRegisteredObject<MobileParty>(MapEventDisabledMethods);
        SetControllerId(client, controllerId);
        RegisterAsPlayerParty(controllerId, CreateRegisteredObject<Hero>(), partyId);
        ConnectPlayerWithTroops(client, controllerId, partyId);
        Server.NetworkSentMessages.Clear();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            party.Party.MapEventSide = mapEvent.AttackerSide;
        }, MapEventDisabledMethods);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        return partyId;
    }

    private void PassTime(TimeSpan time)
    {
        serverTime += time;
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
    }

    private void Disconnect(EnvironmentInstance client)
    {
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(client.NetPeer, default)));
        Server.PumpGameThread();
    }

    private static void RefuseToOpen(EnvironmentInstance client, string mapEventId)
        => client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkFieldBattleOpenRefused(mapEventId)));

    private void AssertMissionKeepsTheBattle(string mapEventId)
    {
        Server.Call(() => Assert.False(ServerBattleModeArbiter.TryClaimSimulation(mapEventId),
            "player simulation must stay refused while a teammate is loading into the mission or fighting in it"));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
    }

    private void AssertSimulationKeepsTheBattle(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.True(ServerBattleModeArbiter.IsClaimed(mapEventId));
            Assert.False(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
    }

    // ------------------------------------------------------------------
    // Shared asserts
    // ------------------------------------------------------------------

    /// <summary>
    /// Asserts the battle INSTANCE is destroyed on the server: no host assignment remains, the battle's
    /// troop reserves are forgotten, and the mission-mode claim was released — broadcast to the clients as
    /// exactly one Unclaimed mode set (so a duplicate teardown cannot double-broadcast).
    /// </summary>
    private void AssertBattleInstanceDestroyed(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.False(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out _),
                "no host assignment should remain for a destroyed battle instance");
            Assert.Empty(Server.Resolve<IBattleTroopLedger>().GetParties(mapEventId));

            Assert.False(ServerBattleModeArbiter.IsClaimed(mapEventId), "the mission claim should be gone");
        });

        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(mapEventId, modeChange.MapEventId);
        Assert.Equal((int)BattleStartMode.Unclaimed, modeChange.Mode);
    }

    /// <summary>
    /// Asserts the map event PERSISTS unresolved after the abandonment: alive on the server and every
    /// client, BattleState still undecided, and no finalize/conclusion ever ran on the server.
    /// </summary>
    private void AssertMapEventPersistsUnresolved(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent),
                "the abandoned map event must persist on the server");
            Assert.Equal(BattleState.None, mapEvent.BattleState);
            Assert.False(mapEvent.IsFinalized, "the abandoned map event must not be finalized");
        });

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent),
                    "the abandoned map event must persist on every client");
                Assert.Equal(BattleState.None, mapEvent.BattleState);
            });
        }

        // Nothing resolved or finalized the event server-side: no conclusion, and FinalizeEventAux never ran (its
        // server postfix would have published MapEventFinalized).
        Assert.Empty(Server.InternalMessages.GetMessages<MapEventConcluded>());
        Assert.Empty(Server.InternalMessages.GetMessages<MapEventFinalized>());
    }

    /// <summary>Counts troops of <paramref name="troop"/> still available to fight in a flattened battle
    /// roster (killed/wounded/routed excluded, exactly as reserve rebuilds exclude them).</summary>
    private static int CountAvailable(FlattenedTroopRoster roster, CharacterObject troop)
    {
        int n = 0;
        foreach (var element in roster)
            if (!element.IsKilled && !element.IsWounded && !element.IsRouted && element.Troop == troop) n++;
        return n;
    }

    /// <summary>The MapEventParty id wrapping a player's party — the key the reserve ledger uses.</summary>
    private string GetMapEventPartyId(string mapEventId, string partyId)
    {
        string mepId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            var mep = mapEvent.AttackerSide.Parties.Concat(mapEvent.DefenderSide.Parties)
                .Last(p => p.Party == party.Party);
            Assert.True(Server.ObjectManager.TryGetId(mep, out mepId));
        }, MapEventDisabledMethods);
        Assert.NotNull(mepId);
        return mepId;
    }
}
