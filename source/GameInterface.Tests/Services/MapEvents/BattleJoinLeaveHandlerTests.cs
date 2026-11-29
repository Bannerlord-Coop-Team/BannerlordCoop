using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.GameMenus;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using LiteNetLib;
using Moq;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Covers send and reservation failure recovery in <see cref="BattleJoinLeaveHandler"/>.</summary>
[Collection(ModInformationRoleCollection.Name)]
public class BattleJoinLeaveHandlerTests : IDisposable
{
    private readonly bool wasServer = ModInformation.IsServer;

    static BattleJoinLeaveHandlerTests()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(Coop.Tests.Mocks.TestNetwork).Module.ModuleHandle);
    }

    public void Dispose()
    {
        ModInformation.IsServer = wasServer;
    }

    [Fact]
    public void Handle_PlayerJoinBattleAttempted_WhenSendAllThrows_AllowsRetryAfterQueuedRollback()
    {
        ModInformation.IsServer = false;

        var mapEvent = ObjectHelper.SkipConstructor<MapEvent>();
        var party = ObjectHelper.SkipConstructor<PartyBase>();
        string mapEventId = "map-event-1";
        string partyId = "party-1";

        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(m => m.TryGetIdWithLogging(mapEvent, out mapEventId)).Returns(true);
        objectManager.Setup(m => m.TryGetIdWithLogging(party, out partyId)).Returns(true);

        var sendCount = 0;
        var network = new Mock<INetwork>();
        network
            .Setup(n => n.SendAll(It.IsAny<NetworkRequestJoinBattle>()))
            .Callback(() =>
            {
                if (++sendCount == 1)
                    throw new InvalidOperationException("network send failed");
            });

        using var rolledBack = new ManualResetEventSlim(false);
        var clearCount = 0;
        var deferralTracker = new Mock<ISiegeJoinMenuDeferralTracker>();
        deferralTracker.Setup(t => t.Clear()).Callback(() =>
        {
            Interlocked.Increment(ref clearCount);
            rolledBack.Set();
        });

        var joinRequests = new BattleJoinRequestTracker();
        using var broker = new MessageBroker();
        using var handler = CreateHandler(broker, objectManager.Object, network.Object, Mock.Of<IPlayerManager>(), deferralTracker.Object, joinRequests);

        bool waitingBeforeRollback = false;
        int clearCountDuringPublish = -1;
        GameThread.Run(() =>
        {
            broker.Publish(this, new PlayerJoinBattleAttempted(party, mapEvent, BattleSideEnum.Defender));
            // A second join in the same frame must wait until the failed encounter is rolled back.
            broker.Publish(this, new PlayerJoinBattleAttempted(party, mapEvent, BattleSideEnum.Defender));
            waitingBeforeRollback = joinRequests.IsWaitingFor(party, mapEvent);
            clearCountDuringPublish = Volatile.Read(ref clearCount);
        }, blocking: true);

        Assert.True(waitingBeforeRollback);
        Assert.Equal(0, clearCountDuringPublish);
        Assert.True(rolledBack.Wait(TimeSpan.FromSeconds(5)), "queued rollback did not run on the next game-thread tick");
        Assert.Equal(1, Volatile.Read(ref clearCount));
        Assert.False(joinRequests.IsWaitingFor(party, mapEvent));
        Assert.Equal(1, sendCount);

        // A subsequent join attempt is no longer blocked by the failed send.
        GameThread.Run(() =>
            broker.Publish(this, new PlayerJoinBattleAttempted(party, mapEvent, BattleSideEnum.Defender)),
            blocking: true);
        Assert.True(joinRequests.IsWaitingFor(party, mapEvent));
        Assert.Equal(2, sendCount);
    }

    [Fact]
    public void Handle_NetworkRequestJoinBattle_WhenReserveJoinThrows_StillSendsRejectedReply()
    {
        ModInformation.IsServer = true;

        var peer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var playerManager = new Mock<IPlayerManager>();
        playerManager
            .Setup(m => m.TryGetPlayer(peer, out It.Ref<Player>.IsAny))
            .Throws(new InvalidOperationException("reservation lookup failed"));

        NetworkJoinBattleReply? sentReply = null;
        var network = new Mock<INetwork>();
        network
            .Setup(n => n.Send(peer, It.IsAny<NetworkJoinBattleReply>()))
            .Callback<NetPeer, IMessage>((_, message) => sentReply = (NetworkJoinBattleReply)message);

        using var broker = new MessageBroker();
        using var handler = CreateHandler(
            broker,
            Mock.Of<IObjectManager>(),
            network.Object,
            playerManager.Object,
            Mock.Of<ISiegeJoinMenuDeferralTracker>(),
            new BattleJoinRequestTracker());

        broker.Publish(peer, new NetworkRequestJoinBattle("req-1", "map-event-1", "party-1", BattleSideEnum.Defender));

        Assert.NotNull(sentReply);
        Assert.Equal("req-1", sentReply!.Value.RequestId);
        Assert.False(sentReply.Value.Accepted);
    }

    private static BattleJoinLeaveHandler CreateHandler(
        IMessageBroker broker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        ISiegeJoinMenuDeferralTracker deferralTracker,
        IBattleJoinRequestTracker joinRequests) =>
        new BattleJoinLeaveHandler(
            broker,
            objectManager,
            network,
            playerManager,
            new MapEventLogger(objectManager),
            Mock.Of<IMapEventInitializationBarrier>(),
            Mock.Of<ISiegeEventInterface>(),
            new SiegeMapEventLeaderReconciler(),
            deferralTracker,
            joinRequests,
            Mock.Of<IMenuOptionsRefresher>());
}