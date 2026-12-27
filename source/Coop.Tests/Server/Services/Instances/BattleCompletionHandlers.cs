using Common.Network;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Moq;
using System;

namespace Coop.Tests.Server.Services.Instances;

/// <summary>The completion handler and the join handler it hears from, in the order the server starts them, on one broker
/// and one join ledger. Everything a test doesn't pass is an empty mock.</summary>
internal sealed class BattleCompletionHandlers : IDisposable
{
    public ServerBattleCompletionHandler Completion { get; }
    public ServerBattleJoinHandler Joins { get; }

    public BattleCompletionHandlers(
        IMessageBroker broker,
        IMissionManager missionManager,
        IPlayerManager playerManager,
        IBattleHostRegistry hostRegistry,
        IBattleCompletionTracker completionTracker,
        IObjectManager? objectManager = null,
        INetwork? network = null,
        IBattleMissionClaim? missionClaim = null,
        IServerMapEventFinalizer? mapEventFinalizer = null)
    {
        var joinLedger = new BattleJoinLedger();
        objectManager ??= Mock.Of<IObjectManager>();
        Completion = new ServerBattleCompletionHandler(
            broker,
            network ?? Mock.Of<INetwork>(),
            missionManager,
            joinLedger,
            objectManager,
            playerManager,
            hostRegistry,
            completionTracker,
            Mock.Of<IBattleTroopReserveBuilder>(),
            Mock.Of<IStalledMapEventResolver>(),
            mapEventFinalizer ?? Mock.Of<IServerMapEventFinalizer>());
        Joins = new ServerBattleJoinHandler(
            broker,
            missionManager,
            joinLedger,
            missionClaim ?? Mock.Of<IBattleMissionClaim>(),
            objectManager,
            playerManager);
    }

    public void Dispose()
    {
        Completion.Dispose();
        Joins.Dispose();
    }
}
