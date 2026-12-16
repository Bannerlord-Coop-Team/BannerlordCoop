using Common;
using Common.Logging;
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
using Serilog.Events;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Reflection;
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

    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleHostRegistry> hostRegistry = new();
    private readonly BattleCompletionTracker tracker = new();
    private readonly ConcurrentQueue<string> warnings = new();
    private readonly Action<string> captureWarning;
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

        handler = new ServerBattleCompletionHandler(
            broker,
            Mock.Of<INetwork>(),
            missionManager,
            objectManager.Object,
            playerManager,
            hostRegistry.Object,
            tracker,
            Mock.Of<IBattleTroopReserveBuilder>(),
            Mock.Of<IStalledMapEventResolver>());

        hostPeer = RegisterPlayer(HostControllerId, port: 52310);
        leaderPeer = RegisterPlayer(LeaderControllerId, port: 52311);
        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(HostControllerId, MapEventId, isFirstMember: true));
        Assert.True(missionManager.TryEnterMission(leaderPeer, LeaderControllerId, MapEventId, out _));
        captureWarning = warnings.Enqueue;
        OutputSinkManager.AddLogCallback(captureWarning, LogEventLevel.Warning);
    }

    /// <summary>Unsubscribes the handler and the warning capture.</summary>
    public void Dispose()
    {
        OutputSinkManager.RemoveLogCallback(captureWarning);
        handler.Dispose();
    }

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
        Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
        broker.Subscribe<MapEventFinalizeAttempted>(FinalizeOnTheSecondAttempt);

        Publish(this, new CampaignTick());

        Assert.Equal(2, broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count());
        Assert.Equal(1, missionManager.GetDiagnostics().ConclusionTombstones);
        Assert.False(tracker.CanApplyRefusedFinalize(MapEventId));
    }

    // A finalize that never closes the battle is retried a bounded number of times, and the battle is named once when
    // the retries run out.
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
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52312);
        var reservationId = Guid.NewGuid();
        Publish(joinerPeer, new BattleJoinAccepted(MapEventId, JoinerControllerId, reservationId));
        Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, reservationId));
        Assert.Equal(5, broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count());

        for (int tick = 0; tick < 10; tick++)
            Publish(this, new CampaignTick());

        Assert.Equal(5, broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count());
        Assert.Single(warnings, line => line.Contains(MapEventId) && line.Contains("no longer retrying"));
        Assert.True(tracker.CanApplyRefusedFinalize(MapEventId));
    }

    // A new mission of the same battle starts its refused finalize attempts afresh.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void NewMissionAfterTheRetriesRanOut_RetriesItsOwnRefusedFinalize()
    {
        handler.ConclusionRetryDelay = TimeSpan.Zero;
        SetAssignment(keptAfterResult: false);
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);
        for (int tick = 0; tick < 10; tick++)
            Publish(this, new CampaignTick());
        Assert.Equal(5, broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count());

        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(HostControllerId, MapEventId, isFirstMember: true));
        Publish(this, new SideLeaderFinalizeRefused(MapEventId, Stopwatch.GetTimestamp()));
        Retreats(hostPeer, HostControllerId);
        for (int tick = 0; tick < 10; tick++)
            Publish(this, new CampaignTick());

        Assert.Equal(10, broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count());
        Assert.Equal(2, warnings.Count(line => line.Contains(MapEventId) && line.Contains("; retrying it")));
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
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());

        Publish(this, new BattleStateChangeProcessed(MapEventId, BattleState.None, applied: false));
        Publish(this, new CampaignTick());

        Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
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
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(this, new CampaignTick());

        var conclusion = Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(BattleState.DefenderVictory, conclusion.BattleState);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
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

        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // A Leave received in the old mission but refused after a new one started is not the new mission's Leave.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void RefusalThatArrivedBeforeANewMissionStarted_IsNotAppliedToIt()
    {
        SetAssignment(keptAfterResult: false);
        Retreats(hostPeer, HostControllerId);
        Retreats(leaderPeer, LeaderControllerId);
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52312);
        Assert.True(missionManager.TryEnterMission(joinerPeer, JoinerControllerId, MapEventId, out _));
        // The Leave arrived after the first mission started and before the second one did.
        var arrivedInTheFirstMission = Stopwatch.GetTimestamp();
        Publish(this, new MissionMemberEntered(JoinerControllerId, MapEventId, isFirstMember: true));

        Publish(this, new SideLeaderFinalizeRefused(MapEventId, arrivedInTheFirstMission));
        Retreats(joinerPeer, JoinerControllerId);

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

    // The State setter reaches for the main party, which this fixture has none of.
    private void FinalizeOnTheSecondAttempt(MessagePayload<MapEventFinalizeAttempted> payload)
    {
        if (broker.Messages.GetMessages<MapEventFinalizeAttempted>().Count() == 2)
            mapEvent._state = MapEventState.WaitingRemoval;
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
