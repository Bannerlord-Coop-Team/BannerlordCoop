using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using Coop.Core.Server.Services.Time.Messages;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using LiteNetLib;
using Missions.Messages;
using Moq;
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
    public BattleAbandonmentTests(ITestOutputHelper output) : base(output) { }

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

        AssertServerForgotTheInstance(mapEventId);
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
    /// refused until the teammate runs out of time or drops, or it would run while the teammate fights in the mission.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeaves_WhileATeammateLoads_RefusesSimulationUntilTheJoinEnds(bool joinExpires)
    {
        var mapEventId = AbandonWhileTeammateLoads(joinExpires ? TimeSpan.Zero : (TimeSpan?)null);
        AssertMissionKeepsTheBattle(mapEventId);

        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CampaignTick());
            if (joinExpires)
                return;

            Assert.True(ServerBattleModeArbiter.IsMissionClaimed(mapEventId), "a teammate with time left keeps the battle");
            broker.Publish(this, new PlayerDisconnected(Clients.ElementAt(1).NetPeer, default));
        });
        Server.PumpGameThread();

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
        var mapEventId = AbandonWhileTeammateLoads(TimeSpan.Zero);
        var teammate = Clients.ElementAt(1);
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
        AssertBattleInstanceDestroyed(mapEventId);
        Server.NetworkSentMessages.Clear();

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("ctrl-B", mapEventId, 0));
        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal((int)BattleStartMode.Mission, modeChange.Mode);
        Server.NetworkSentMessages.Clear();
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionLeft("ctrl-B", mapEventId));
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a teammate who gets in while a player simulation runs takes the battle over once that simulation is stopped.
    /// It stays open for them, also when the stopping player leads the side, and their win ends it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void SimulationIsStopped_WhileATeammateFightsInTheMission_LeavesTheBattleToThem(bool sideLeaderStops)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-Leader", "ctrl-Enemy", "ctrl-Ally");
        string stopperId, stopperPartyId, fighterId, fighterPartyId;
        if (sideLeaderStops)
        {
            (stopperId, stopperPartyId) = ("ctrl-Leader", partyIds[0]);
            (fighterId, fighterPartyId) = ("ctrl-Ally", partyIds[2]);
        }
        else
        {
            (stopperId, stopperPartyId) = ("ctrl-Ally", partyIds[2]);
            (fighterId, fighterPartyId) = ("ctrl-Leader", partyIds[0]);
        }
        var stopper = Clients.First();
        var fighter = Clients.ElementAt(1);
        SimulateWhileATeammateGetsIn(mapEventId, stopperId, stopperPartyId, fighterId);

        StopSimulation(stopper, mapEventId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal((int)BattleStartMode.Mission, modeChange.Mode);
        AssertMapEventPersistsUnresolved(mapEventId);
        // A side leader goes back to the encounter menu. Anybody else leaves the battle, so only the fighter can still ask.
        Server.Call(() => Assert.Equal(sideLeaderStops, Server.GetRegisteredObject<MobileParty>(stopperPartyId).MapEvent != null));
        Assert.False(sideLeaderStops
            ? RequestSimulation(stopper, mapEventId, stopperPartyId)
            : RequestSimulation(fighter, mapEventId, fighterPartyId));
        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));

        EnterBattle(fighter, mapEventId);
        fighter.Call(() =>
        {
            Assert.True(fighter.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            fighter.Resolve<INetwork>().SendAll(
                new NetworkBattleResultReady(mapEventId, BattleState.AttackerVictory, assignment.Epoch));
        }, VictoryConclusionDisabledMethods());

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.Equal(BattleState.AttackerVictory, conclusion.BattleState);
        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
    }

    /// <summary>#2987: a cancel message that can't be sent doesn't keep the battle from the teammate in the mission.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    public void SimulationIsStopped_CancelMessageFails_StillLeavesTheBattleToTheTeammate()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-Leader", "ctrl-Enemy", "ctrl-Ally");
        var serverNetwork = Server.Resolve<INetwork>();
        var network = new Mock<INetwork>();
        network.Setup(n => n.Send(It.IsAny<NetPeer>(), It.IsAny<IMessage>()))
            .Callback((NetPeer peer, IMessage message) => serverNetwork.Send(peer, message));
        network.Setup(n => n.SendAll(It.Is<IMessage>(message => message is NetworkBattleSimulationCancelled)))
            .Throws(new InvalidOperationException("send failed"));
        Server.Resolve<BattleSimulationRunHandler>().Dispose();
        using var handler = new BattleSimulationRunHandler(Server.Resolve<IMessageBroker>(), network.Object, Server.ObjectManager,
            Server.Resolve<IMapEventLogger>(), Server.Resolve<IPlayerManager>(), Server.Resolve<IRetreatedMapEventPartyTracker>(),
            Server.Resolve<IOrderAttackRule>(), Server.Resolve<IBattleMissionClaim>(), Server.Resolve<BattleStartCoordinator>());
        SimulateWhileATeammateGetsIn(mapEventId, "ctrl-Leader", partyIds[0], "ctrl-Ally");

        StopSimulation(Clients.First(), mapEventId);

        network.VerifyAll();
        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal((int)BattleStartMode.Mission, modeChange.Mode);
        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        AssertMapEventPersistsUnresolved(mapEventId);
        ServerBattleModeArbiter.Release(mapEventId);
    }

    /// <summary>#2987: a simulation start that fails after it took the battle hands it on like a stopped simulation does,
    /// leaves no observer on it, which would send the next joiner into a simulation, and an earlier retreat still counts.</summary>
    [Theory]
    [InlineData(true, BattleStartMode.Mission)]
    [InlineData(false, BattleStartMode.Unclaimed)]
    [Trait("Requirement", "BR-003")]
    public void SimulationStartFails_HandsTheBattleOn(bool teammateIsInTheMission, BattleStartMode expected)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("ctrl-A", clients[0].NetPeer);
            playerManager.BindRegisteredPeer("ctrl-B", clients[1].NetPeer);
            // Set by hand, because a normal entry claims the battle in the same step and refuses the simulation.
            if (teammateIsInTheMission)
                Assert.True(Server.Resolve<IMissionManager>().TryEnterMission(clients[1].NetPeer, "ctrl-B", mapEventId, out _));
            Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(Server.GetRegisteredObject<MapEvent>(mapEventId),
                Server.GetRegisteredObject<MobileParty>(partyIds[0]).Party);
        });
        Server.NetworkSentMessages.Clear();

        var harmony = new Harmony($"{nameof(BattleAbandonmentTests)}.{Guid.NewGuid():N}");
        var setup = AccessTools.Method(typeof(MapEvent), nameof(MapEvent.SimulateBattleSetup));
        harmony.Patch(setup, prefix: new HarmonyMethod(typeof(BattleAbandonmentTests), nameof(FailSimulationSetup)));
        simulationSetupFailed = false;
        try
        {
            Assert.False(RequestSimulation(clients[0], mapEventId, partyIds[0]));
        }
        finally
        {
            harmony.Unpatch(setup, HarmonyPatchType.Prefix, harmony.Id);
        }

        Assert.True(simulationSetupFailed, "the start was refused before it reached the failing setup");
        Assert.Equal((int)expected, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>()).Mode);
        Assert.Equal(teammateIsInTheMission, ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        Server.Call(() =>
        {
            var battle = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Assert.Null(battle.BattleObserver);
            Assert.True(Server.Resolve<IRetreatedMapEventPartyTracker>().IsRetreated(
                battle, Server.GetRegisteredObject<MobileParty>(partyIds[0]).Party));
        });
        ServerBattleModeArbiter.Release(mapEventId);
    }

    private static bool simulationSetupFailed;

    private static void FailSimulationSetup()
    {
        simulationSetupFailed = true;
        throw new InvalidOperationException("no simulation");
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

    /// <summary>#2987: two players attack at once, so each is sent into the mission twice. A teammate who can't open the first
    /// one may still be loading the second.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void TeammateCannotOpenTheFirstOfTwoStarts_KeepsTheBattleUntilTheSecondIsRefusedToo()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        PreparePlayersForMissionStart(new[] { "ctrl-A", "ctrl-B" }, partyIds);
        RequestMissionStart(clients[0], mapEventId, partyIds[0]);
        RequestMissionStart(clients[1], mapEventId, partyIds[1]);
        Assert.Equal(4, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        Server.NetworkSentMessages.Clear();

        RefuseToOpen(clients[1], mapEventId);
        EnterFromTheFirstStart(clients[0], "ctrl-A", mapEventId);
        // Their game already has the first start's mission open.
        RefuseToOpen(clients[0], mapEventId, start: 1);
        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        AssertMissionKeepsTheBattle(mapEventId);

        RefuseToOpen(clients[1], mapEventId);
        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a teammate attacks while a player is on their way into the mission or in it, so a second start goes out to that
    /// player. It can reach them right after they left and send them back in, so it keeps the battle until they answer it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void PlayerLeaves_WhileASecondStartIsOnItsWayToThem_KeepsTheBattleUntilTheyAnswerIt(bool attacksBeforeTheEntry)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B");
        var clients = Clients.ToArray();
        PreparePlayersForMissionStart(new[] { "ctrl-A", "ctrl-B" }, partyIds);
        RequestMissionStart(clients[0], mapEventId, partyIds[0]);
        if (attacksBeforeTheEntry)
            RequestMissionStart(clients[1], mapEventId, partyIds[1]);
        EnterFromTheFirstStart(clients[0], "ctrl-A", mapEventId);
        if (!attacksBeforeTheEntry)
            RequestMissionStart(clients[1], mapEventId, partyIds[1]);
        Server.NetworkSentMessages.Clear();

        Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        RefuseToOpen(clients[1], mapEventId);
        RefuseToOpen(clients[1], mapEventId);
        AssertMissionKeepsTheBattle(mapEventId);

        RefuseToOpen(clients[0], mapEventId, start: 1);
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
        var joiner = Clients.Last();
        var joinerPartyId = CreateRegisteredObject<MobileParty>(MapEventDisabledMethods);
        SetControllerId(joiner, "ctrl-Joiner");
        RegisterAsPlayerParty("ctrl-Joiner", CreateRegisteredObject<Hero>(), joinerPartyId);
        EnterBattle(Clients.First(), mapEventId);
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("ctrl-Joiner", joiner.NetPeer);
            Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));
        });
        Server.NetworkSentMessages.Clear();
        joiner.Call(() =>
        {
            Assert.True(joiner.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(joiner.ObjectManager.TryGetObject<MobileParty>(joinerPartyId, out var party));
            party.Party.MapEventSide = mapEvent.AttackerSide;
        }, MapEventDisabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        Server.NetworkSentMessages.Clear();

        DepartBattle("ctrl-A", mapEventId, wasRetreat: true, isInstanceEmpty: true);

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a wounded teammate stands in the encounter menu when a player attacks into the open mission. The server sends
    /// them a start too and their game opens nothing, so the last player leaving frees the battle at once.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeaves_AfterAWoundedTeammateWasSentIntoTheOpenMission_FreesTheBattle()
    {
        var (mapEventId, partyIds, heroIds) = SetupCoopBattleWithHeroes("ctrl-Late", "ctrl-Enemy", "ctrl-Wounded");
        var clients = Clients.ToArray();
        var late = clients[0];
        var wounded = clients[1];
        SetControllerId(wounded, "ctrl-Wounded");
        PreparePlayersForMissionStart(new[] { "ctrl-Late" }, partyIds);
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("ctrl-Wounded", wounded.NetPeer);
            Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));
        });
        wounded.Call(() =>
        {
            Campaign.Current.MainParty = wounded.GetRegisteredObject<MobileParty>(partyIds[2]);
            var hero = wounded.GetRegisteredObject<Hero>(heroIds[2]);
            using (new AllowedThread())
                hero.HitPoints = 1;
            Game.Current.PlayerTroop = hero.CharacterObject;
            Assert.True(Hero.MainHero.IsWounded);
        });
        var launcher = new Mock<ICoopFieldBattleLauncher>();
        using var handler = new BattleMissionOpenHandler(wounded.Resolve<IMessageBroker>(), wounded.ObjectManager,
            wounded.Resolve<INetwork>(), wounded.Resolve<IPlayerEncounterInterface>(), getFieldLauncher: () => launcher.Object);

        RequestMissionStart(late, mapEventId, partyIds[0]);
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        Server.NetworkSentMessages.Clear();
        wounded.PumpGameThread();

        var start = Assert.Single(wounded.InternalMessages.GetMessages<NetworkStartAttackMission>());
        var refusal = Assert.Single(wounded.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());
        Assert.NotEqual(Guid.Empty, start.ReservationId);
        Assert.Equal(start.ReservationId, refusal.ReservationId);
        launcher.VerifyNoOtherCalls();
        AssertMissionKeepsTheBattle(mapEventId);

        Server.SimulateMessage(late.NetPeer, new NetworkMissionEntered("ctrl-Late", mapEventId, 0));
        Server.SimulateMessage(late.NetPeer, new NetworkMissionLeft("ctrl-Late", mapEventId));

        AssertBattleInstanceDestroyed(mapEventId);
        AssertMapEventPersistsUnresolved(mapEventId);
    }

    /// <summary>
    /// #2987: a reinforcing player leaves the mission and then the battle while the side leader still loads. That ends only
    /// their own join, so the battle stays with the leader.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LastPlayerLeavesTheBattle_WhileTheSideLeaderLoads_KeepsItForTheLeader()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-Leader", "ctrl-Enemy", "ctrl-Ally");
        var ally = Clients.ElementAt(1);
        SetControllerId(ally, "ctrl-Ally");
        PreparePlayersForMissionStart(new[] { "ctrl-Leader", "ctrl-Ally" }, partyIds);
        RequestMissionStart(ally, mapEventId, partyIds[2]);
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        Server.NetworkSentMessages.Clear();
        EnterBattle(ally, mapEventId);
        Server.SimulateMessage(ally.NetPeer, new NetworkMissionEntered("ctrl-Ally", mapEventId, 0));
        Server.SimulateMessage(ally.NetPeer, new NetworkMissionLeft("ctrl-Ally", mapEventId));

        string? allyBaseId = null;
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetId(
            Server.GetRegisteredObject<MobileParty>(partyIds[2]).Party, out allyBaseId)));
        ally.Call(() => ally.Resolve<INetwork>().SendAll(new NetworkRequestLeaveBattle(allyBaseId!, finishLocalMenus: false)),
            MapEventDisabledMethods);

        Server.Call(() => Assert.Null(Server.GetRegisteredObject<MobileParty>(partyIds[2]).MapEvent));
        AssertMissionKeepsTheBattle(mapEventId);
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

    // The server sends ctrl-A and ctrl-B into the mission, and ctrl-A fights and retreats before ctrl-B has loaded.
    private string AbandonWhileTeammateLoads(TimeSpan? reservationTimeout = null)
    {
        if (reservationTimeout.HasValue)
            Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = reservationTimeout.Value;
        var mapEventId = SendBothPlayersIntoTheMission();
        var first = Clients.First();
        EnterBattle(first, mapEventId);
        Server.SimulateMessage(first.NetPeer, new NetworkMissionEntered("ctrl-A", mapEventId, 0));
        Server.SimulateMessage(first.NetPeer, new NetworkMissionLeft("ctrl-A", mapEventId));
        return mapEventId;
    }

    // ctrl-A attacks and the server sends ctrl-A and ctrl-B into the mission. Neither has opened it yet.
    private string SendBothPlayersIntoTheMission()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B");
        PreparePlayersForMissionStart(new[] { "ctrl-A", "ctrl-B" }, partyIds);
        RequestMissionStart(Clients.First(), mapEventId, partyIds[0]);
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        Server.NetworkSentMessages.Clear();
        return mapEventId;
    }

    // The player clicks "Send troops". Returns whether the server lets them.
    private bool RequestSimulation(EnvironmentInstance client, string mapEventId, string partyId)
    {
        var requestId = Guid.NewGuid().ToString();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            requestId, (int)BattleStartMode.Simulation, mapEventId, partyId)), MapEventDisabledMethods);
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>(),
            reply => reply.RequestId == requestId).Accepted;
    }

    // The first client's player clicks "Send troops", and the second client's player gets into the mission meanwhile.
    private void SimulateWhileATeammateGetsIn(string mapEventId, string simulatorId, string simulatorPartyId, string teammateId)
    {
        var simulator = Clients.First();
        var teammate = Clients.ElementAt(1);
        SetControllerId(simulator, simulatorId);
        SetControllerId(teammate, teammateId);
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(simulatorId, simulator.NetPeer);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(teammateId, teammate.NetPeer);
        });
        Assert.True(RequestSimulation(simulator, mapEventId, simulatorPartyId));
        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered(teammateId, mapEventId, 0));
        Assert.False(ServerBattleModeArbiter.IsMissionClaimed(mapEventId));
        Server.NetworkSentMessages.Clear();
    }

    private void StopSimulation(EnvironmentInstance client, string mapEventId) =>
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkCancelBattleSimulation(mapEventId)), MapEventDisabledMethods);

    // Refuses the client's start with this number, or the oldest one it hasn't refused yet.
    private static void RefuseToOpen(EnvironmentInstance client, string mapEventId, int? start = null)
    {
        int refused = client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>().Count();
        var reservationId = client.InternalMessages.GetMessages<NetworkStartAttackMission>().ElementAt(start ?? refused).ReservationId;
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleOpenRefused(mapEventId, reservationId)));
    }

    private void EnterFromTheFirstStart(EnvironmentInstance client, string controllerId, string mapEventId) =>
        Server.SimulateMessage(client.NetPeer, new NetworkMissionEntered(controllerId, mapEventId, 0,
            client.InternalMessages.GetMessages<NetworkStartAttackMission>().First().ReservationId));

    private void AssertMissionKeepsTheBattle(string mapEventId)
    {
        Server.Call(() => Assert.False(ServerBattleModeArbiter.TryClaimSimulation(mapEventId),
            "player simulation must stay refused while a teammate is loading into the mission or fighting in it"));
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
        AssertServerForgotTheInstance(mapEventId);

        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(mapEventId, modeChange.MapEventId);
        Assert.Equal((int)BattleStartMode.Unclaimed, modeChange.Mode);
    }

    private void AssertServerForgotTheInstance(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.False(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out _),
                "no host assignment should remain for a destroyed battle instance");
            Assert.Empty(Server.Resolve<IBattleTroopLedger>().GetParties(mapEventId));

            Assert.False(ServerBattleModeArbiter.IsClaimed(mapEventId));
        });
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
