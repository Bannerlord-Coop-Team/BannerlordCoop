using Common;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.GameMenus;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using LiteNetLib;
using Moq;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Covers reservation failure recovery in <see cref="BattleJoinLeaveHandler"/>.</summary>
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
    public void Handle_NetworkRequestJoinBattle_WhenReserveJoinThrows_StillSendsRejectedReply()
    {
        ModInformation.IsServer = true;

        var peer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var playerManager = new Mock<IPlayerManager>();
        playerManager
            .Setup(m => m.TryGetPlayer(peer, out It.Ref<Player>.IsAny))
            .Throws(new InvalidOperationException("reservation lookup failed"));

        var replies = new List<NetworkJoinBattleReply>();
        var network = new Mock<INetwork>();
        network
            .Setup(n => n.Send(peer, It.IsAny<NetworkJoinBattleReply>()))
            .Callback<NetPeer, IMessage>((_, message) => replies.Add((NetworkJoinBattleReply)message));

        using var broker = new MessageBroker();
        using var handler = CreateHandler(
            broker,
            Mock.Of<IObjectManager>(),
            network.Object,
            playerManager.Object,
            Mock.Of<ISiegeJoinMenuDeferralTracker>(),
            new BattleJoinRequestTracker());

        broker.Publish(peer, new NetworkRequestJoinBattle("req-1", "map-event-1", "party-1", BattleSideEnum.Defender));

        var reply = Assert.Single(replies);
        Assert.Equal("req-1", reply.RequestId);
        Assert.False(reply.Accepted);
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