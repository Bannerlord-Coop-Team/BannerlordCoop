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
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Instances;

/// <summary>
/// An emptied battle with an accepted join still pending waits for that join to enter, cancel, refuse or expire. One
/// emptied without a result stays open, unless its side leader's finalize was refused while another player hosted it.
/// </summary>
public class ServerBattleCompletionHandlerAbandonedJoinTests : IDisposable
{
    private const string MapEventId = "map-event-abandoned";
    private const string HostControllerId = "host";
    private const string JoinerControllerId = "joiner";
    private const string LeaderControllerId = "leader";

    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleHostRegistry> hostRegistry = new();
    private readonly Mock<IBattleCompletionTracker> completionTracker = new();
    private readonly Mock<IObjectManager> objectManager = new();
    private readonly MapEvent mapEvent = (MapEvent)RuntimeHelpers.GetUninitializedObject(typeof(MapEvent));
    private readonly PlayerManager playerManager;
    private readonly MissionManager missionManager;
    private readonly ServerBattleCompletionHandler handler;
    private readonly NetPeer hostPeer;

    /// <summary>Puts the host in the battle with its result already reported, so emptying it concludes it.</summary>
    public ServerBattleCompletionHandlerAbandonedJoinTests()
    {
        playerManager = new PlayerManager(
            Mock.Of<ILogger>(),
            Mock.Of<IObjectManager>(),
            Mock.Of<IControllerIdProvider>(),
            broker);
        missionManager = new MissionManager(playerManager);

        var assignment = new BattleHostAssignment(HostControllerId, Array.Empty<string>(), epoch: 1);
        hostRegistry
            .Setup(registry => registry.TryGet(MapEventId, out assignment))
            .Returns(true);

        BattleState abandonedState = BattleState.DefenderVictory;
        int abandonedEpoch = 1;
        int abandonedMemberCount = 1;
        completionTracker
            .Setup(tracker => tracker.TryConcludeAbandoned(
                MapEventId,
                out abandonedState,
                out abandonedEpoch,
                out abandonedMemberCount))
            .Returns(true);

        MapEvent battle = mapEvent;
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(MapEventId, out battle)).Returns(true);

        handler = new ServerBattleCompletionHandler(
            broker,
            Mock.Of<INetwork>(),
            missionManager,
            objectManager.Object,
            playerManager,
            hostRegistry.Object,
            completionTracker.Object,
            Mock.Of<IBattleTroopReserveBuilder>());

        hostPeer = RegisterPlayer(HostControllerId, port: 52300);
        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
    }

    /// <summary>Unsubscribes the handler under test.</summary>
    public void Dispose() => handler.Dispose();

    [Fact]
    public void HostLeavingWithoutAPendingJoin_ConcludesTheBattle()
    {
        HostLeaves();

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void HostLeavingWithAPendingJoin_HoldsTheConclusion()
    {
        Reserve(RegisterPlayer(JoinerControllerId, port: 52301), out _);

        HostLeaves();

        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void CancelledJoin_ConcludesTheHeldBattle()
    {
        Reserve(RegisterPlayer(JoinerControllerId, port: 52302), out var reservationId);
        HostLeaves();
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, reservationId));

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void RefusedOpen_ConcludesTheHeldBattle()
    {
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52303);
        Reserve(joinerPeer, out _);
        HostLeaves();
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(joinerPeer, new NetworkFieldBattleOpenRefused(MapEventId));

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void ExpiredJoin_ConcludesTheHeldBattle()
    {
        handler.JoinReservationTimeout = TimeSpan.Zero;
        Reserve(RegisterPlayer(JoinerControllerId, port: 52304), out _);
        HostLeaves();
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());

        Publish(this, new CampaignTick());

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void EnteredJoin_KeepsTheBattleOpenForItsOwnResult()
    {
        var joinerPeer = RegisterPlayer(JoinerControllerId, port: 52305);
        Reserve(joinerPeer, out _);
        HostLeaves();

        Assert.True(missionManager.TryEnterMission(joinerPeer, JoinerControllerId, MapEventId, out _));
        Publish(this, new MissionMemberEntered(JoinerControllerId, MapEventId, isFirstMember: true));
        Publish(this, new CampaignTick());

        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void RefusedLeave_FinalizesTheBattleOnceEveryoneRetreatedWithoutAResult()
    {
        var leaderPeer = LeaderLeaveRefusedWhileInTheBattle(port: 52306);
        NoResultReported();

        Retreats(leaderPeer, LeaderControllerId);
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());

        Retreats(hostPeer, HostControllerId);

        var finalize = Assert.Single(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
        Assert.Same(mapEvent, finalize.MapEvent);
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void RefusedLeave_LeavesABattleWithAResultToItsConclusion()
    {
        var leaderPeer = LeaderLeaveRefusedWhileInTheBattle(port: 52307);

        Retreats(leaderPeer, LeaderControllerId);
        Retreats(hostPeer, HostControllerId);

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Empty(broker.Messages.GetMessages<MapEventFinalizeAttempted>());
    }

    // Removes the host from the mission and tells the handler, as the membership handler does.
    private void HostLeaves()
    {
        Assert.True(missionManager.TryLeaveMission(hostPeer, HostControllerId, MapEventId, out _));
        Publish(this, new MissionMemberDeparted(
            HostControllerId, MapEventId, wasRetreat: false, isInstanceEmpty: true, withdraws: false));
    }

    // Puts the side leader in the battle with the host, then refuses its Leave the way the finalize handler does.
    private NetPeer LeaderLeaveRefusedWhileInTheBattle(int port)
    {
        var leaderPeer = RegisterPlayer(LeaderControllerId, port);
        Assert.True(missionManager.TryEnterMission(leaderPeer, LeaderControllerId, MapEventId, out _));
        Publish(this, new MapEventFinalizeRefused(MapEventId));
        return leaderPeer;
    }

    // Retreats a member from the mission and tells the handler, as the membership handler does.
    private void Retreats(NetPeer peer, string controllerId)
    {
        Assert.True(missionManager.TryLeaveMission(peer, controllerId, MapEventId, out var departure));
        Publish(this, new MissionMemberDeparted(
            controllerId, MapEventId, wasRetreat: true, departure.IsInstanceEmpty, withdraws: true));
    }

    // Nobody reported a result, so the emptied battle has none to conclude with.
    private void NoResultReported()
    {
        BattleState noState = BattleState.None;
        int noEpoch = 0;
        int noMembers = 0;
        completionTracker
            .Setup(tracker => tracker.TryConcludeAbandoned(MapEventId, out noState, out noEpoch, out noMembers))
            .Returns(false);
    }

    // Publishes a message and waits for the handler's game-thread work to run.
    private void Publish<T>(object source, T message) where T : IMessage
    {
        broker.Publish(source, message);
        GameThread.Run(() => { }, blocking: true);
    }

    // Accepts a join for the given peer, which the handler holds as pending until it resolves.
    private void Reserve(NetPeer peer, out Guid reservationId)
    {
        reservationId = Guid.NewGuid();
        Publish(peer, new BattleJoinAccepted(MapEventId, JoinerControllerId, reservationId));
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
