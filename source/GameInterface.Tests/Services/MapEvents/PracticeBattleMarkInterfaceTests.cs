using Common.Network;
using Common.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using Moq;
using TaleWorlds.CampaignSystem.MapEvents;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Which of the running battles a player is told about.</summary>
public class PracticeBattleMarkInterfaceTests
{
    [Fact]
    public void SendMarks_NamesOnlyThePracticeBattles()
    {
        var practice = ObjectHelper.SkipConstructor<MapEvent>();
        var ordinary = ObjectHelper.SkipConstructor<MapEvent>();
        var registry = new PracticeBattleRegistry();
        registry.Mark(practice);
        var objectManager = new Mock<IObjectManager>();
        var practiceId = "practice";
        var ordinaryId = "ordinary";
        objectManager.Setup(manager => manager.TryGetIdWithLogging(practice, out practiceId)).Returns(true);
        objectManager.Setup(manager => manager.TryGetIdWithLogging(ordinary, out ordinaryId)).Returns(true);
        var network = new Mock<INetwork>();

        new PracticeBattleMarkInterface(network.Object, objectManager.Object, registry).SendMarks(null, new[] { ordinary, practice });

        network.Verify(sender => sender.Send(It.IsAny<NetPeer>(),
            It.Is<NetworkPracticeBattleMarked>(mark => mark.MapEventId == practiceId)), Times.Once);
        network.VerifyNoOtherCalls();
    }
}
