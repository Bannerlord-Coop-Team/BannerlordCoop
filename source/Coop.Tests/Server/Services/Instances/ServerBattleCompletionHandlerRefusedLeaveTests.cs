using Common;
using Coop.Api.Messaging;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using Coop.Tests.Mocks;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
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
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Instances;

/// <summary>A side leader's refused finalize, against the real completion tracker: it applies whether it arrives before
/// or after the mission empties, waits for an unresolved result, and is not inherited by a new mission.</summary>
public class ServerBattleCompletionHandlerRefusedLeaveTests : IDisposable
{
    private const string MapEventId = "map-event-refused-leave";
    private const string HostControllerId = "host";
    private const string LeaderControllerId = "leader";
    private const string JoinerControllerId = "joiner";

    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleHostRegistry> hostRegistry = new();
    private readonly Mock<IServerMapEventFinalizer> finalizer = new();
    private int finalizeAttempts;
    // The finalizer mock reports a failed finalize unless a test changes this.
    private bool finalizeSucceeds;
    private readonly BattleCompletionTracker tracker = new();
    private readonly TestNetwork network = new();
    private readonly PlayerManager playerManager;
    private readonly MissionManager missionManager;
    private readonly MapEvent mapEvent = (MapEvent)RuntimeHelpers.GetUninitializedObject(typeof(MapEvent));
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
        var mapEvent = this.mapEvent;
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(MapEventId, out mapEvent)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(MapEventId, out mapEvent)).Returns(true);
        finalizer.Setup(f => f.TryFinalize(It.IsAny<MapEvent>()))
            .Callback(() => finalizeAttempts++)
            .Returns(() => finalizeSucceeds);

        handler = new ServerBattleCompletionHandler(
            broker,
            network,
            missionManager,
            new BattleJoinLedger(),
            Mock.Of<IBattleMissionClaim>(),
            objectManager.Object,
            playerManager,
            hostRegistry.Object,
            tracker,
            Mock.Of<IBattleTroopReserveBuilder>(),
            Mock.Of<IStalledMapEventResolver>(),
            finalizer.Object);

        hostPeer = RegisterPlayer(HostControllerId, "127.0.0.2");
        leaderPeer = RegisterPlayer(LeaderControllerId, "127.0.0.3");
        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(HostControllerId, MapEventId, isFirstMember: true));
        Assert.True(missionManager.TryEnterMission(leaderPeer, LeaderControllerId, MapEventId, out _));
    }

    /// <summary>Unsubscribes the handler.</summary>
    public void Dispose()
    {
        handler.Dispose();
    }

    [Fact]
    [Trait("Requirement", "BR-017")]
    public void EmptiedWithoutAResult_AppliesTheRefusedLeave()
    {
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(leaderPeer, LeaderControllerId);
        Assert.Equal(0, finalizeAttempts);

        Retreats(hostPeer, HostControllerId);

        Assert.Equal(1, finalizeAttempts);
        // This fixture's finalize does not run, so the battle stays open and its fence rolls back.
        var diagnostics = missionManager.GetDiagnostics();
        Assert.Equal(0, diagnostics.ConcludingInstances);
        Assert.Equal(0, diagnostics.ConclusionTombstones);
    }

    // A finalize that leaves the battle open keeps the leader's only Leave, so the conclusion retry applies it again.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void FinalizeLeavingTheBattleOpen_AppliesTheRefusedLeaveWhenTheRetryFinalizes()
    {
        handler.ConclusionRetryDelay = TimeSpan.Zero;
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);
        Assert.Equal(1, finalizeAttempts);
        finalizeSucceeds = true;

        Publish(this, new CampaignTick());

        Assert.Equal(2, finalizeAttempts);
        Assert.Equal(1, missionManager.GetDiagnostics().ConclusionTombstones);
        Assert.False(tracker.CanApplyRefusedFinalize(MapEventId));
    }

    // A finalize that never closes the battle is retried a bounded number of times.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void FinalizeThatKeepsLeavingTheBattleOpen_StopsRetryingAfterFiveAttempts()
    {
        handler.ConclusionRetryDelay = TimeSpan.Zero;
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);
        for (int tick = 0; tick < 3; tick++)
            Publish(this, new CampaignTick());
        // The fifth attempt comes from a cancelled join while the fourth one's retry is still queued.
        var joinerPeer = RegisterPlayer(JoinerControllerId, "127.0.0.4");
        var reservationId = Guid.NewGuid();
        Publish(this, new BattleJoinAccepted(MapEventId, JoinerControllerId, reservationId, joinerPeer, entersMission: true));
        Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, reservationId));
        Assert.Equal(5, finalizeAttempts);

        for (int tick = 0; tick < 10; tick++)
            Publish(this, new CampaignTick());

        Assert.Equal(5, finalizeAttempts);
        // A battle event past the cap still tries once, but nothing queues another retry.
        var lateReservationId = Guid.NewGuid();
        Publish(this, new BattleJoinAccepted(MapEventId, JoinerControllerId, lateReservationId, joinerPeer, entersMission: true));
        Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, lateReservationId));
        Assert.Equal(6, finalizeAttempts);
        for (int tick = 0; tick < 10; tick++)
            Publish(this, new CampaignTick());

        Assert.Equal(6, finalizeAttempts);
        Assert.True(tracker.CanApplyRefusedFinalize(MapEventId));
    }

    // A refusal that finds another conclusion holding the fence is kept, so the retry after that conclusion rolls back
    // applies it.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void RefusalBlockedByAHeldFence_IsAppliedOnTheRetry()
    {
        handler.ConclusionRetryDelay = TimeSpan.Zero;
        SetAssignment(keptAfterResult: false);
        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);
        Assert.True(missionManager.TryBeginEmptyInstanceConclusion(MapEventId));
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Assert.Equal(0, finalizeAttempts);

        Publish(this, new BattleStateChangeProcessed(MapEventId, BattleState.None, applied: false));
        Publish(this, new CampaignTick());

        Assert.Equal(1, finalizeAttempts);
    }

    // A refusal recorded for an already empty mission gets no later departure to apply it, so recording applies it.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void RefusalRecordedAfterTheMissionEmptied_AppliesTheRefusedLeave()
    {
        SetAssignment(keptAfterResult: false);
        Retreats(hostPeer, HostControllerId);
        Retreats(leaderPeer, LeaderControllerId);
        Assert.Equal(0, finalizeAttempts);

        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));

        Assert.Equal(1, finalizeAttempts);
    }

    // A kept host's result that the leader contradicts is not settled when the mission empties: Q7 concludes it later.
    [Fact]
    [Trait("Requirement", "BR-017")]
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
        Assert.Equal(0, finalizeAttempts);
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(this, new CampaignTick());

        var conclusion = Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(BattleState.DefenderVictory, conclusion.BattleState);
        Assert.Equal(0, finalizeAttempts);
    }

    // A join held the first abandonment, so the joiner's mission is a new one that needs its own Leave (BR-104).
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void NewMissionAfterAHeldAbandonment_DoesNotApplyTheOldRefusal()
    {
        var joinerPeer = EmptyWhileAJoinIsPending();

        Assert.True(missionManager.TryEnterMission(joinerPeer, JoinerControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(JoinerControllerId, MapEventId, isFirstMember: true));
        Retreats(joinerPeer, JoinerControllerId);

        Assert.Equal(0, finalizeAttempts);
    }

    // Records the leader's refusal and empties the mission while a join is pending, so only that join holds the battle.
    private NetPeer EmptyWhileAJoinIsPending()
    {
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        var joinerPeer = RegisterPlayer(JoinerControllerId, "127.0.0.4");
        Publish(this, new BattleJoinAccepted(MapEventId, JoinerControllerId, Guid.NewGuid(), joinerPeer, entersMission: true));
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

    // Registers a connected player for the controller and returns its peer. Each peer needs its own address, because
    // NetPeer compares by endpoint and TestNetwork gives every peer the same port.
    private NetPeer RegisterPlayer(string controllerId, string ipAddress)
    {
        var peer = network.CreatePeer(ipAddress);
        var player = new Player(controllerId, string.Empty, string.Empty, string.Empty, string.Empty);
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, peer));
        return peer;
    }
}
