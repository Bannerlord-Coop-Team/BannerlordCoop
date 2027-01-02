using Common.Messaging;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Villages;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using Moq;
using System;
using Xunit;

namespace GameInterface.Tests.Services.Villages;

public class ClientDeferredForceTransferScreenTrackerTests
{
    [Fact]
    public void OpenDuringMission_OpensParkedPoolOnceOnCampaignTickOutsideMission()
    {
        var broker = new MessageBroker();
        var villageInterface = new Mock<IVillageHostileActionInterface>();
        using var subject = new ClientDeferredForceTransferScreenTracker(broker, villageInterface.Object);

        subject.OpenForceTransferLootScreen(DeferredPool("req-1"), inMission: true);
        subject.OpenParkedForceTransferScreen(inMission: true);
        villageInterface.Verify(x => x.OpenForceTransferLootScreenNow(It.IsAny<ForceTransferPoolData>()), Times.Never());

        broker.Publish(this, new CampaignTick());
        broker.Publish(this, new CampaignTick());

        villageInterface.Verify(x => x.OpenForceTransferLootScreenNow(
            It.Is<ForceTransferPoolData>(pool => pool.RequestId == "req-1")), Times.Once());
        villageInterface.VerifyNoOtherCalls();
    }

    [Fact]
    public void OpenDuringMission_ReplacesEarlierParkedPool()
    {
        var broker = new MessageBroker();
        var villageInterface = new Mock<IVillageHostileActionInterface>();
        using var subject = new ClientDeferredForceTransferScreenTracker(broker, villageInterface.Object);

        subject.OpenForceTransferLootScreen(DeferredPool("req-1"), inMission: true);
        subject.OpenForceTransferLootScreen(DeferredPool("req-2"), inMission: true);
        broker.Publish(this, new CampaignTick());

        villageInterface.Verify(x => x.OpenForceTransferLootScreenNow(
            It.Is<ForceTransferPoolData>(pool => pool.RequestId == "req-2")), Times.Once());
        villageInterface.VerifyNoOtherCalls();
    }

    [Fact]
    public void OpenOutsideMission_OpensImmediatelyAndDoesNotReopenOnTick()
    {
        var broker = new MessageBroker();
        var villageInterface = new Mock<IVillageHostileActionInterface>();
        using var subject = new ClientDeferredForceTransferScreenTracker(broker, villageInterface.Object);

        subject.OpenForceTransferLootScreen(DeferredPool("req-1"));

        villageInterface.Verify(x => x.OpenForceTransferLootScreenNow(
            It.Is<ForceTransferPoolData>(pool => pool.RequestId == "req-1")), Times.Once());

        broker.Publish(this, new CampaignTick());
        villageInterface.VerifyNoOtherCalls();
    }

    private static ForceTransferPoolData DeferredPool(string requestId)
    {
        return new ForceTransferPoolData(
            VillageHostileAction.ForceSupplies,
            "party",
            "settlement",
            requestId,
            Array.Empty<ItemRosterElementData>(),
            null,
            0);
    }
}
