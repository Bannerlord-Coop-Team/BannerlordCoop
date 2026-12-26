using Common;
using Common.Messaging;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Connection.Handlers;
using Coop.Tests.Mocks;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using System.Runtime.CompilerServices;
using Xunit;

namespace Coop.Tests.Server.Services.Connection;

[Collection(ModInformationRoleCollection.Name)]
public class PracticeBattleMarkSnapshotHandlerTests
{
    static PracticeBattleMarkSnapshotHandlerTests()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(TestNetwork).Module.ModuleHandle);
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    public void PlayerCampaignSynchronized_SendsTheMarksOnlyToTheConnectedCurrentPeerOfAPlayer(bool isConnected, bool isCurrent, int expectedSends)
    {
        var wasServer = ModInformation.IsServer;
        ModInformation.IsServer = true;

        try
        {
            var messageBroker = new MessageBroker();
            var marks = new Mock<IPracticeBattleMarkInterface>();
            var peer = new TestNetwork().CreatePeer();
            if (!isConnected) peer.Disconnect();
            var player = new Player("controller", "hero", "party", "clan", "character");
            var playerManager = new Mock<IPlayerManager>();
            playerManager.Setup(manager => manager.TryGetCurrentPlayer(peer, out player)).Returns(isCurrent);
            using var handler = new PracticeBattleMarkSnapshotHandler(messageBroker, playerManager.Object, marks.Object);

            messageBroker.Publish(this, new PlayerCampaignSynchronized(peer));
            GameThread.Run(() => { }, blocking: true);

            marks.Verify(sender => sender.SendMarks(peer), Times.Exactly(expectedSends));
        }
        finally
        {
            ModInformation.IsServer = wasServer;
        }
    }
}
