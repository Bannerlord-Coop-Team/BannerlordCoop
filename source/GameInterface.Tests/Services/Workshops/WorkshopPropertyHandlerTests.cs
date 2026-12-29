using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using Coop.Tests.Mocks;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops.Data;
using GameInterface.Services.Workshops.Handlers;
using GameInterface.Services.Workshops.Messages;
using GameInterface.Services.Workshops.Patches;
using Moq;
using Serilog;
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using Xunit;

namespace GameInterface.Tests.Services.Workshops;

/// <summary>Checks workshop creation and property updates received in the same frame.</summary>
public class WorkshopPropertyHandlerTests
{
    static WorkshopPropertyHandlerTests()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(TestNetwork).Module.ModuleHandle);
    }

    [Fact]
    public void CapitalChangeWhileCreationIsQueued_AppliesToTheNewWorkshop()
    {
        using var broker = new MessageBroker();
        var objects = new ObjectManager(Mock.Of<ILogger>());
        var network = Mock.Of<INetwork>();
        using var creation = new WorkshopHandler(broker, objects, network);
        using var properties = new WorkshopPropertyHandler(broker, network, objects);
        var settlement = ObjectHelper.SkipConstructor<Settlement>();
        var data = new WorkshopCreatedData("Workshop_1", "town_ES1", "smithy", 2, 1);

        // Keep the settlement registration pending until both messages have arrived.
        using var release = new ManualResetEventSlim();
        GameThread.EnqueueSafe(() =>
        {
            if (release.Wait(TimeSpan.FromSeconds(10)))
                objects.AddExisting(data.SettlementId, settlement, data.SettlementHandle);
        });
        try
        {
            broker.Publish(this, new NetworkCreateWorkshop(data));
            broker.Publish(this, new NetworkWorkshopChangeProperty(PropertyType.Capital, data.WorkshopId, "450", ""));
        }
        finally
        {
            release.Set();
            GameThread.Run(() => { }, blocking: true);
        }

        Assert.True(objects.TryGetObject<Workshop>(data.WorkshopId, out var workshop));
        Assert.Same(settlement, workshop.Settlement);
        Assert.Equal(450, workshop.Capital);
    }
}
