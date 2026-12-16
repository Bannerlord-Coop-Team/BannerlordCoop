using Common;
using Common.Messaging;
using Common.Network;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Missions.Messages;
using Moq;
using Serilog;
using System;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Instances;

/// <summary>A side leader's refused finalize, against the real completion tracker: it applies whether it arrives before
/// or after the mission empties, it waits for an unresolved result, and no new mission or simulation of the battle
/// inherits it.</summary>
public class ServerBattleCompletionHandlerRefusedLeaveTests : IDisposable
{
    private const string MapEventId = "map-event-refused-leave";
    private const string HostControllerId = "host";
    private const string LeaderControllerId = "leader";
    private const string JoinerControllerId = "joiner";

    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleHostRegistry> hostRegistry = new();
    private readonly PlayerManager playerManager;
    private readonly MissionManager missionManager;
    private readonly ServerBattleCompletionHandler handler;
    private readonly NetPeer hostPeer;
    private readonly NetPeer leaderPeer;

    /// <summary>Puts the host and the side leader in the battle.</summary>
    public ServerBattleCompletionHandlerRefusedLeaveTests()
    {
        playerManager = new PlayerManager(
            Mock.Of<ILogger>(),
            Mock.Of<IObjectManager>(),
            Mock.Of<IControllerIdProvider>(),
            broker);
        missionManager = new MissionManager(playerManager);

        var objectManager = new Mock<IObjectManager>();
        var mapEvent = (MapEvent)RuntimeHelpers.GetUninitializedObject(typeof(MapEvent));
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(MapEventId, out mapEvent)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(MapEventId, out mapEvent)).Returns(true);

        handler = new ServerBattleCompletionHandler(
            broker,
            Mock.Of<INetwork>(),
            missionManager,
            objectManager.Object,
            playerManager,
            hostRegistry.Object,
            new BattleCompletionTracker(),
            Mock.Of<IBattleTroopReserveBuilder>());

        hostPeer = RegisterPlayer(HostControllerId, port: 52310);
        leaderPeer = RegisterPlayer(LeaderControllerId, port: 52311);
        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
        Assert.True(missionManager.TryEnterMission(leaderPeer, LeaderControllerId, MapEventId, out _));
    }

    /// <summary>Unsubscribes the handler under test.</summary>
    public void Dispose() => handler.Dispose();

    [Fact]
    [Trait("Requirement", "BR-017")]
    public void EmptiedWithoutAResult_AppliesTheRefusedLeave()
    {
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(leaderPeer, LeaderControllerId);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());

        Retreats(hostPeer, HostControllerId);

        Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
        // This fixture's finalize does not run, so the battle stays open and its fence rolls back.
        var diagnostics = missionManager.GetDiagnostics();
        Assert.Equal(0, diagnostics.ConcludingInstances);
        Assert.Equal(0, diagnostics.ConclusionTombstones);
    }

    // A refusal recorded for an already empty mission gets no later departure to apply it, so recording applies it.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void RefusalRecordedAfterTheMissionEmptied_AppliesTheRefusedLeave()
    {
        SetAssignment(keptAfterResult: false);
        Retreats(hostPeer, HostControllerId);
        Retreats(leaderPeer, LeaderControllerId);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());

        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));

        Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // A kept host's result that the leader contradicts is not settled when the mission empties: Q7 concludes it later.
    [Fact]
    public void ConflictingResultWithAKeptHost_ConcludesAtTheDeadlineInsteadOfFinalizing()
    {
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Publish(hostPeer, new NetworkBattleResultReady(MapEventId, BattleState.DefenderVictory, hostEpoch: 1));
        Publish(leaderPeer, new NetworkBattleResultReady(MapEventId, BattleState.AttackerVictory, hostEpoch: 1));
        Retreats(hostPeer, HostControllerId);
        // The server marks the host kept only once it has left with a result.
        SetAssignment(keptAfterResult: true);
        handler.KeptHostReportTimeout = TimeSpan.Zero;
        Publish(this, new BattleHostAssignmentChanged(MapEventId));

        Retreats(leaderPeer, LeaderControllerId);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(this, new CampaignTick());

        var conclusion = Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(BattleState.DefenderVictory, conclusion.BattleState);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // A join held the first abandonment, so the joiner's mission is a new one that needs its own Leave (BR-104).
    [Fact]
    public void NewMissionAfterAHeldAbandonment_DoesNotApplyTheOldRefusal()
    {
        var joinerPeer = EmptyWhileAJoinIsPending();

        Assert.True(missionManager.TryEnterMission(joinerPeer, JoinerControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(JoinerControllerId, MapEventId, isFirstMember: true));
        Retreats(joinerPeer, JoinerControllerId);

        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // A Leave received in the old mission but refused after a new one started is not the new mission's Leave.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void RefusalThatArrivedBeforeANewMissionStarted_IsNotAppliedToIt()
    {
        SetAssignment(keptAfterResult: false);
        var arrivedAt = Stopwatch.GetTimestamp();
        Retreats(hostPeer, HostControllerId);
        Retreats(leaderPeer, LeaderControllerId);
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52312);
        Assert.True(missionManager.TryEnterMission(joinerPeer, JoinerControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(JoinerControllerId, MapEventId, isFirstMember: true));

        Publish(this, new SideLeaderFinalizeRefused(MapEventId, arrivedAt));
        Retreats(joinerPeer, JoinerControllerId);

        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // A simulation started while a join held the emptied battle now runs on it, so releasing that join must not end it.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void SimulationStartedWhileAJoinHeldTheEmptiedBattle_DoesNotApplyTheRefusal()
    {
        var joinerPeer = EmptyWhileAJoinIsPending();

        Publish(this, new BattleSimulationStarted(MapEventId));
        // The joiner leaving the battle releases its join without a reservation id.
        Publish(joinerPeer, new BattleJoinCancelled(MapEventId, JoinerControllerId));

        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // The control for the simulation case below: the join's expiry alone releases the battle to the refusal.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void JoinExpiringWithoutASimulation_AppliesTheRefusal()
    {
        handler.JoinReservationTimeout = TimeSpan.Zero;
        EmptyWhileAJoinIsPending();
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());

        Publish(this, new CampaignTick());

        Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    [Fact]
    [Trait("Requirement", "BR-017")]
    public void JoinExpiringUnderASimulation_DoesNotApplyTheRefusal()
    {
        handler.JoinReservationTimeout = TimeSpan.Zero;
        EmptyWhileAJoinIsPending();

        Publish(this, new BattleSimulationStarted(MapEventId));
        Publish(this, new CampaignTick());

        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // Records the leader's refusal and empties the mission while a join is pending, so only that join holds the battle.
    private NetPeer EmptyWhileAJoinIsPending()
    {
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52312);
        Publish(joinerPeer, new BattleJoinAccepted(MapEventId, JoinerControllerId, Guid.NewGuid()));
        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);
        return joinerPeer;
    }

    // The server's assignment for the battle, with the host's result kept after it left or not.
    private void SetAssignment(bool keptAfterResult)
    {
        var assignment = new BattleHostAssignment(HostControllerId, Array.Empty<string>(), epoch: 1, isNaval: true,
            keptAfterResult: keptAfterResult);
        hostRegistry.Setup(registry => registry.TryGet(MapEventId, out assignment)).Returns(true);
    }

    // Retreats a member from the mission and tells the handler, as the membership handler does.
    private void Retreats(NetPeer peer, string controllerId)
    {
        Assert.True(missionManager.TryLeaveMission(peer, controllerId, MapEventId, out var departure));
        Publish(this, new MissionMemberDeparted(
            controllerId, MapEventId, wasRetreat: true, departure.IsInstanceEmpty, withdraws: true));
    }

    // Publishes a message and waits for the handler's game-thread work to run.
    private void Publish<T>(object source, T message) where T : IMessage
    {
        broker.Publish(source, message);
        GameThread.Run(() => { }, blocking: true);
    }

    // Registers a connected player for the controller and returns its peer.
    private NetPeer RegisterPlayer(string controllerId, int port)
    {
        var peer = CreatePeer(port);
        var player = new Player(controllerId, string.Empty, string.Empty, string.Empty, string.Empty);
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, peer));
        return peer;
    }

    // Builds a detached peer for the given port.
    private static NetPeer CreatePeer(int port) => (NetPeer)PeerConstructor.Invoke(new object[]
    {
        new NetManager(null),
        new IPEndPoint(IPAddress.Loopback, port),
        port,
    });
}
