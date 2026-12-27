using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Diagnostics;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #4141 and #3629: the server finalizing a battle its players are still fighting (a peace decision, say) ends their
/// missions, instead of letting them finish a battle whose result the server then throws away.
/// </summary>
public class MapEventFinalizedMidMissionTests : MissionTestEnvironment
{
    private static readonly string[] ControllerIds = { "host", "successor" };

    public MapEventFinalizedMidMissionTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ServerFinalizesBattle_WhilePlayersFightInItsMission_EndsTheirMissions()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var clients = Clients.ToArray();
        using var fixture = new MissionEngineFixture();
        var missions = clients.Select((client, i) => EnterBattleMission(fixture, client, ControllerIds[i], mapEventId)).ToArray();
        AssertHost(clients[0], mapEventId, "host", "successor");

        foreach (var client in clients)
            client.InternalMessages.Clear();

        FinalizeOnServer(mapEventId);

        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>().Count());
        for (int i = 0; i < clients.Length; i++)
        {
            Assert.True(missions[i].EndMissionCalled, $"{ControllerIds[i]} is still in the finalized battle's mission");
            Assert.Single(clients[i].InternalMessages.GetMessages<ShowLocalizedInformation>());
        }
    }

    [Fact]
    public void EmptyingAttackerSide_WhilePlayersFight_KeepsTheBattleUntilTheirResultsConcludeIt()
    {
        var (mapEventId, partyIds) = SetupCoopBattle(ControllerIds);
        var clients = Clients.ToArray();
        using var fixture = new MissionEngineFixture();
        var missions = clients.Select((client, i) => EnterBattleMission(fixture, client, ControllerIds[i], mapEventId)).ToArray();
        AssertHost(clients[0], mapEventId, "host", "successor");

        EmptyAttackerSideMidMission(mapEventId, partyIds[0]);

        Assert.All(missions, mission => Assert.False(mission.EndMissionCalled));

        SendResults(clients, mapEventId, BattleState.DefenderVictory);

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(BattleState.DefenderVictory, conclusion.BattleState);
        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
    }

    [Fact]
    [Trait("Requirement", "BR-017")]
    public void EmptiedSide_PlayersLeaveWithoutAResult_BattleStillEnds()
    {
        var (mapEventId, partyIds) = SetupCoopBattle(ControllerIds);
        var clients = Clients.ToArray();
        using var fixture = new MissionEngineFixture();
        for (int i = 0; i < clients.Length; i++)
            EnterBattleMission(fixture, clients[i], ControllerIds[i], mapEventId);

        EmptyAttackerSideMidMission(mapEventId, partyIds[0]);

        Server.Call(() => Server.SimulateMessage(clients[0].NetPeer, new NetworkMissionLeft(ControllerIds[0], mapEventId)),
            MapEventDisabledMethods);
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _),
            "the successor is still in the mission"));

        Server.Call(() => Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionLeft(ControllerIds[1], mapEventId)),
            MapEventDisabledMethods);

        Assert.Empty(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        foreach (var instance in clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyIds[1], out var defenderParty));
                Assert.Null(defenderParty.MapEvent);
            });
        }
    }

    [Fact]
    public void PlayersConcludeTheirBattle_KeepTheirMissionsForTheResults()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var clients = Clients.ToArray();
        using var fixture = new MissionEngineFixture();
        var missions = clients.Select((client, i) => EnterBattleMission(fixture, client, ControllerIds[i], mapEventId)).ToArray();

        SendResults(clients, mapEventId, BattleState.AttackerVictory);

        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
        Assert.All(missions, mission => Assert.False(mission.EndMissionCalled));
    }

    // A late end message for a battle the player already left must not end the mission it is in now.
    [Fact]
    public void EndMessageForAnotherBattle_LeavesTheCurrentMissionRunning()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var client = Clients.First();
        using var fixture = new MissionEngineFixture();
        var mission = OpenBattleMission(fixture, client, "battle-the-player-is-in-now");
        client.InternalMessages.Clear();

        client.SimulateMessage(Server.NetPeer, new NetworkEndBattleMission(mapEventId));

        Assert.False(mission.EndMissionCalled);
        Assert.Empty(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
    }

    // Native CheckMissionEnded sets MissionEnded when the result is ready but keeps the mission open on the scoreboard.
    [Theory]
    [InlineData(Mission.State.Continuing, true)]
    [InlineData(Mission.State.EndingNextFrame, false)]
    [InlineData(Mission.State.Over, false)]
    public void EndMessageAfterTheResultIsReady_EndsOnlyAMissionNotTearingDown(Mission.State state, bool expectEnded)
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var client = Clients.First();
        using var fixture = new MissionEngineFixture();
        var mission = OpenBattleMission(fixture, client, mapEventId);
        mission.Shell._missionEnded = true;
        mission.Shell.CurrentState = state;

        client.SimulateMessage(Server.NetPeer, new NetworkEndBattleMission(mapEventId));

        Assert.Equal(expectEnded, mission.EndMissionCalled);
    }

    // The refused entry reply can land while the scene still loads, and native AfterStart sets Continuing once it is done.
    [Fact]
    public void EndMessageWhileTheMissionLoads_EndsItOnTheFirstTickAfterLoading()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var client = Clients.First();
        using var fixture = new MissionEngineFixture();
        var mission = OpenBattleMission(fixture, client, mapEventId);
        var logic = mission.Shell.MissionBehaviors.OfType<BattleResultReadyLogic>().Single();
        client.InternalMessages.Clear();
        mission.Shell.CurrentState = Mission.State.Initializing;

        client.SimulateMessage(Server.NetPeer, new NetworkEndBattleMission(mapEventId));
        Assert.False(mission.EndMissionCalled);

        mission.Shell.CurrentState = Mission.State.Continuing;
        client.Call(() => logic.OnMissionTick(0f));
        client.Call(() => logic.OnMissionTick(0f));

        Assert.True(mission.EndMissionCalled);
        Assert.Single(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
    }

    [Fact]
    public void ServerFinalizesBattle_WhileAJoinerIsStillEntering_EndsTheJoinersMission()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var (host, joiner) = (Clients.First(), Clients.Last());
        using var fixture = new MissionEngineFixture();
        EnterBattleMission(fixture, host, "host", mapEventId);
        AcceptJoin(joiner, "successor", mapEventId);
        var joinerMission = OpenBattleMission(fixture, joiner, mapEventId);

        FinalizeOnServer(mapEventId);

        Assert.True(joinerMission.EndMissionCalled);
    }

    // The joiner opens its mission only after the end message, so the refused entry has to tell it again. One whose join ran
    // out before the battle ended got no end message at all.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JoinerEnteringAfterTheFinalize_IsRefusedAndLeavesTheMission(bool joinRanOut)
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var joiner = Clients.Last();
        using var fixture = new MissionEngineFixture();
        if (joinRanOut)
            Server.Call(() => { Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = TimeSpan.Zero; });
        AcceptJoin(joiner, "successor", mapEventId);
        if (joinRanOut)
        {
            // The next tick drops the expired join.
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()), MapEventDisabledMethods);
        }

        FinalizeOnServer(mapEventId);
        var joinerMission = OpenBattleMission(fixture, joiner, mapEventId);
        Server.SimulateMessage(joiner.NetPeer, new NetworkMissionEntered("successor", mapEventId, 0));

        Assert.True(joinerMission.EndMissionCalled);
        Server.Call(() => Assert.False(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out _)));
    }

    // The expired join releases the emptied battle to the refused finalize with nobody left to get an end message.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void JoinerEnteringAfterTheRefusedFinalizeOnExpiry_IsRefusedAndLeavesTheMission()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var (host, joiner) = (Clients.First(), Clients.Last());
        using var fixture = new MissionEngineFixture();
        EnterBattleMission(fixture, host, "host", mapEventId);
        Server.Call(() =>
        {
            Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = TimeSpan.Zero;
            Server.Resolve<IMessageBroker>().Publish(this,
                new SideLeaderFinalizeRefused(mapEventId, Stopwatch.GetTimestamp()));
        });
        AcceptJoin(joiner, "successor", mapEventId);
        Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId));
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _),
            "the pending join holds the emptied battle until it expires"));

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()), MapEventDisabledMethods);
        Server.Call(() =>
        {
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _));
            var diagnostics = Server.Resolve<IMissionManager>().GetDiagnostics();
            Assert.Equal(0, diagnostics.ConcludingInstances);
            Assert.Equal(1, diagnostics.ConclusionTombstones);
        });
        var joinerMission = OpenBattleMission(fixture, joiner, mapEventId);
        Server.SimulateMessage(joiner.NetPeer, new NetworkMissionEntered("successor", mapEventId, 0));

        Assert.True(joinerMission.EndMissionCalled);
        Server.Call(() => Assert.False(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out _)));
    }

    // Several server handlers hear of the last departure. Only one of them may recheck the battle, because every recheck
    // spends one of the few attempts to finalize it.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void LastMemberLeaves_AfterARefusedFinalize_SpendsOneAttempt()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var host = Clients.First();
        using var fixture = new MissionEngineFixture();
        EnterBattleMission(fixture, host, "host", mapEventId);
        AssertHost(Server, mapEventId, "host");
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this,
            new SideLeaderFinalizeRefused(mapEventId, Stopwatch.GetTimestamp())));
        var harmony = new Harmony($"{nameof(MapEventFinalizedMidMissionTests)}.{Guid.NewGuid():N}");
        finalizeAttempts = 0;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(MapEvent), nameof(MapEvent.FinalizeEventAux)),
                prefix: new HarmonyMethod(typeof(MapEventFinalizedMidMissionTests), nameof(CountAndSkipFinalize))
                {
                    priority = Priority.First,
                });

            Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        Assert.Equal(1, finalizeAttempts);
        AssertNoHost(Server, mapEventId);
    }

    private static int finalizeAttempts;

    // Leaves the battle open, because a finalize that works would hide a second attempt.
    private static bool CountAndSkipFinalize()
    {
        finalizeAttempts++;
        return false;
    }

    // The host can only finalize from its menu while it is host, and leaving the mission hands that to the successor.
    [Fact]
    public void HostLeavesForTheMenu_WhileTheSuccessorFights_SuccessorKeepsTheBattle()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var (host, successor) = (Clients.First(), Clients.Last());
        using var fixture = new MissionEngineFixture();
        EnterBattleMission(fixture, host, "host", mapEventId);
        var successorMission = EnterBattleMission(fixture, successor, "successor", mapEventId);

        Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId));
        host.Call(() => host.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId)),
            MapEventDisabledMethods);

        AssertHost(Server, mapEventId, "successor");
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
        Assert.False(successorMission.EndMissionCalled);
    }

    [Fact]
    public void HostFinalizeArrivesBeforeItsMissionLeave_EndsTheBattleOnceTheMissionEmpties()
    {
        var (mapEventId, _) = SetupCoopBattle(ControllerIds);
        var (host, successor) = (Clients.First(), Clients.Last());
        using var fixture = new MissionEngineFixture();
        EnterBattleMission(fixture, host, "host", mapEventId);
        var successorMission = EnterBattleMission(fixture, successor, "successor", mapEventId);
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId)));

        // Finalize uses the campaign message path while MissionLeft uses the mission relay. Deliver the finalize
        // first to model the ordering that left the migrated host's party attached to a destroyed map event.
        host.Call(() => host.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId)),
            MapEventDisabledMethods);

        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
        Assert.False(successorMission.EndMissionCalled);

        Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId));

        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
        AssertHost(Server, mapEventId, "successor");
        Assert.False(successorMission.EndMissionCalled);

        Server.SimulateMessage(successor.NetPeer, new NetworkMissionLeft("successor", mapEventId));

        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
    }

    private void FinalizeOnServer(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            mapEvent.FinalizeEvent();
        }, MapEventDisabledMethods);
    }

    // The only attacker's party leaves the battle while the players are in its mission, which must not end it (#5306).
    private void EmptyAttackerSideMidMission(string mapEventId, string attackerPartyId)
    {
        Server.Call(() =>
        {
            Assert.True(ServerBattleModeArbiter.TryClaimMission(mapEventId));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(attackerPartyId, out var attackerParty));
            Assert.True(Server.Resolve<IStalledMapEventResolver>().HasOccupiedBattleMission(mapEvent));

            attackerParty.Party.MapEventSide = null;

            Assert.Empty(mapEvent.AttackerSide.Parties);
            Assert.Equal(BattleState.None, mapEvent.BattleState);
            Assert.False(mapEvent.IsFinalized);
        }, MapEventDisabledMethods);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
    }

    private void SendResults(EnvironmentInstance[] clients, string mapEventId, BattleState state)
    {
        foreach (var client in clients)
        {
            client.Call(() =>
            {
                Assert.True(client.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
                client.Resolve<INetwork>().SendAll(new NetworkBattleResultReady(mapEventId, state, assignment.Epoch));
            }, VictoryConclusionDisabledMethods());
        }
    }

    private MockMission EnterBattleMission(MissionEngineFixture fixture, EnvironmentInstance client, string controllerId, string mapEventId)
    {
        Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
        EnterBattle(client, mapEventId);
        Server.SimulateMessage(client.NetPeer, new NetworkMissionEntered(controllerId, mapEventId, 0));
        return OpenBattleMission(fixture, client, mapEventId);
    }

    private void AcceptJoin(EnvironmentInstance joiner, string controllerId, string mapEventId)
    {
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, joiner.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this,
                new BattleJoinAccepted(mapEventId, controllerId, Guid.NewGuid(), joiner.NetPeer, entersMission: true));
        });
    }

    // A headless mission carrying the battle logic that answers the server's end message for its own battle.
    private static MockMission OpenBattleMission(MissionEngineFixture fixture, EnvironmentInstance client, string instanceId)
    {
        MockMission? mission = null;
        client.Call(() =>
        {
            mission = fixture.CreateMission(client);
            mission.Shell.CurrentState = Mission.State.Continuing;
            var logic = new BattleResultReadyLogic(
                Mock.Of<IBattleResultCommitter>(),
                Mock.Of<ISiegeEngineStateReporter>(),
                client.Resolve<IMessageBroker>(),
                Mock.Of<IBattleSession>(session => session.InstanceId == instanceId),
                Mock.Of<IBattleDeploymentCoordinator>(),
                Mock.Of<INetwork>());
            logic.Mission = mission.Shell;
            mission.Shell.MissionBehaviors.Add(logic);
        });
        return mission!;
    }
}
