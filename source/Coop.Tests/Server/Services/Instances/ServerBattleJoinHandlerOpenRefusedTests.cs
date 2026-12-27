using Common;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Instances;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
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
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Instances;

/// <summary>
/// A client that opens no mission for a battle start tells the server, which releases that start's pending join so the
/// battle's claim and conclusion do not wait for the reservation to expire.
/// </summary>
public class ServerBattleJoinHandlerOpenRefusedTests : IDisposable
{
    private const string MapEventId = "map-event-1";
    private const string HostControllerId = "host";
    private const string JoinerControllerId = "joiner";

    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleHostRegistry> hostRegistry = new();
    private readonly Mock<IBattleCompletionTracker> completionTracker = new();
    private readonly PlayerManager playerManager;
    private readonly MissionManager missionManager;
    private readonly BattleCompletionHandlers handlers;

    public ServerBattleJoinHandlerOpenRefusedTests()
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

        // The host already reported its result, so the battle concludes as soon as no join holds it.
        completionTracker
            .Setup(tracker => tracker.TryReconcile(
                MapEventId,
                It.IsAny<IReadOnlyCollection<string>>(),
                HostControllerId,
                1,
                out It.Ref<BattleState>.IsAny,
                It.IsAny<bool>(),
                It.IsAny<bool>()))
            .Returns((
                string _,
                IReadOnlyCollection<string> _,
                string _,
                int _,
                out BattleState concludedState,
                bool canConclude,
                bool _) =>
            {
                concludedState = BattleState.DefenderVictory;
                return canConclude;
            });

        handlers = new BattleCompletionHandlers(broker, missionManager, playerManager, hostRegistry.Object,
            completionTracker.Object);

        var hostPeer = RegisterPlayer(HostControllerId, port: 52200);
        Assert.True(missionManager.TryEnterMission(hostPeer, HostControllerId, MapEventId, out _));
    }

    public void Dispose() => handlers.Dispose();

    // The handler marshals its work onto the game thread, which this assembly's pump runs. A blocking no-op queued
    // behind that work returns once the work itself has run.
    private static void Drain() => GameThread.Run(() => { }, blocking: true);

    [Fact]
    public void RefusedOpenReleasesTheSendersJoinAndConcludesTheBattle()
    {
        var peer = RegisterPlayer(JoinerControllerId, port: 52201);
        var start = Reserve(peer, MapEventId, JoinerControllerId);
        AssertHeld();

        broker.Publish(peer, new NetworkBattleOpenRefused(MapEventId, start));
        Drain();

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    // A naval raid's refusal names no start.
    [Fact]
    public void RefusalNamingNoStartReleasesOnlyTheOldestStartOfTheSender()
    {
        var peer = RegisterPlayer(JoinerControllerId, port: 52210);
        Reserve(peer, MapEventId, JoinerControllerId);
        var newerStart = Reserve(peer, MapEventId, JoinerControllerId);

        broker.Publish(peer, new NetworkBattleOpenRefused(MapEventId, Guid.Empty));
        Drain();
        AssertHeld();

        // Only the newer start is left, so taking it back ends the wait.
        broker.Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, newerStart));
        Drain();
        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void RefusalNamingAStartKeepsTheOtherMissionStartOfTheSender()
    {
        // The client refuses the second of two starts while it is still loading the first.
        var peer = RegisterPlayer(JoinerControllerId, port: 52211);
        var loadingStart = Reserve(peer, MapEventId, JoinerControllerId);
        var refusedStart = Reserve(peer, MapEventId, JoinerControllerId);

        broker.Publish(peer, new NetworkBattleOpenRefused(MapEventId, refusedStart));
        Drain();
        AssertHeld();

        broker.Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, loadingStart));
        Drain();
        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateRefusalOfAnEndedStartKeepsTheNewerJoin(bool entersMission)
    {
        var peer = RegisterPlayer(JoinerControllerId, port: 52212);
        var endedStart = Reserve(peer, MapEventId, JoinerControllerId);
        Reserve(peer, MapEventId, JoinerControllerId, entersMission);
        // The first join is gone, as after it expired, before its answer arrives.
        broker.Publish(this, new BattleJoinCancelled(MapEventId, JoinerControllerId, endedStart));
        Drain();

        broker.Publish(peer, new NetworkBattleOpenRefused(MapEventId, endedStart));
        Drain();

        AssertHeld();
    }

    [Fact]
    public void RefusedOpenReleasesTheSendersMenuJoinToo()
    {
        var peer = RegisterPlayer(JoinerControllerId, port: 52202);
        Reserve(peer, MapEventId, JoinerControllerId, entersMission: false);
        AssertHeld();
        var start = Reserve(peer, MapEventId, JoinerControllerId);

        broker.Publish(peer, new NetworkBattleOpenRefused(MapEventId, start));
        Drain();

        Assert.Single(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    [Fact]
    public void PeerWithNoPlayerIsIgnored()
    {
        var peer = RegisterPlayer(JoinerControllerId, port: 52203);
        var start = Reserve(peer, MapEventId, JoinerControllerId);

        broker.Publish(CreatePeer(52204), new NetworkBattleOpenRefused(MapEventId, start));
        Drain();

        AssertHeld();
    }

    [Fact]
    public void PeerReplacedByAReconnectIsIgnored()
    {
        var stalePeer = RegisterPlayer(JoinerControllerId, port: 52205);
        var start = Reserve(stalePeer, MapEventId, JoinerControllerId);
        Assert.True(playerManager.TryGetPlayer(JoinerControllerId, out var joiner));
        Assert.True(playerManager.TrySetPeer(joiner, CreatePeer(52206)));

        broker.Publish(stalePeer, new NetworkBattleOpenRefused(MapEventId, start));
        Drain();

        AssertHeld();
    }

    [Fact]
    public void RefusalKeepsAnotherPlayersJoin()
    {
        var sender = RegisterPlayer(JoinerControllerId, port: 52207);
        var otherPlayer = RegisterPlayer("other-player", port: 52208);
        var othersStart = Reserve(otherPlayer, MapEventId, "other-player");

        broker.Publish(sender, new NetworkBattleOpenRefused(MapEventId, othersStart));
        Drain();

        AssertHeld();
    }

    [Fact]
    public void RefusalForAnotherBattleKeepsTheJoin()
    {
        var sender = RegisterPlayer(JoinerControllerId, port: 52209);
        var start = Reserve(sender, MapEventId, JoinerControllerId);

        broker.Publish(sender, new NetworkBattleOpenRefused("other-map-event", start));
        Drain();

        AssertHeld();
    }

    // Asks the handler to conclude again, which it may only do once no join is pending.
    private void AssertHeld()
    {
        broker.Publish(this, new BattleHostAssignmentChanged(MapEventId));
        Drain();
        Assert.Empty(broker.Messages.GetMessages<AuthoritativeBattleConclusionRequested>());
    }

    private NetPeer RegisterPlayer(string controllerId, int port)
    {
        var peer = CreatePeer(port);
        var player = new Player(controllerId, string.Empty, string.Empty, string.Empty, string.Empty);
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, peer));
        return peer;
    }

    private Guid Reserve(NetPeer peer, string mapEventId, string controllerId, bool entersMission = true)
    {
        var reservationId = Guid.NewGuid();
        broker.Publish(this, new BattleJoinAccepted(mapEventId, controllerId, reservationId, peer, entersMission));
        Drain();
        return reservationId;
    }

    private static NetPeer CreatePeer(int port) => (NetPeer)PeerConstructor.Invoke(new object[]
    {
        new NetManager(null),
        new IPEndPoint(IPAddress.Loopback, port),
        port,
    });
}
