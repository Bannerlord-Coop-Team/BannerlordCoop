using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Inventory;
using GameInterface.Services.Inventory.Handlers;
using GameInterface.Services.Inventory.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements;
using GameInterface.Services.Workshops.Interfaces;
using GameInterface.Services.Villages.Interfaces;
using Moq;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Inventory.Handlers;

public class TradeHandlerTests
{
    [Fact]
    public void TryResolveLeftRemainder_SkipsEmptyTombstoneSlots()
    {
        // Vanilla leaves default (null item, zero amount) slots behind when a kind
        // is fully taken. The strict mock proves they are skipped before any
        // registry lookup: a lookup with null would throw.
        var grain = new ItemObject("grain");
        string grainId = "ItemObject_grain";
        var objectManager = new Mock<IObjectManager>(MockBehavior.Strict);
        objectManager.Setup(m => m.TryGetId(It.IsNotNull<object>(), out grainId)).Returns(true);
        var handler = CreateHandler(objectManager.Object);

        var data = new[]
        {
            new ItemRosterElement(new EquipmentElement(grain, null), 2),
            default(ItemRosterElement),
        };

        Assert.True(handler.TryResolveLeftRemainder(data, out var remainder, out var error));
        Assert.Null(error);
        var single = Assert.Single(remainder);
        Assert.Equal(grainId, single.itemId);
        Assert.Equal(2, single.amount);
    }

    [Fact]
    public void TryResolveLeftRemainder_RejectsNullItemWithNegativeAmount()
    {
        var objectManager = new Mock<IObjectManager>(MockBehavior.Loose);
        var handler = CreateHandler(objectManager.Object);

        var data = new[]
        {
            new ItemRosterElement(new EquipmentElement((ItemObject)null, (ItemModifier)null), -1),
        };

        Assert.False(handler.TryResolveLeftRemainder(data, out _, out var error));
        Assert.Contains("[0/1]", error);
        Assert.Contains("Amount=-1", error);
        Assert.Contains("ItemNull=True", error);
    }

    [Fact]
    public void TryResolveLeftRemainder_RejectsNullItemWithPositiveAmount()
    {
        string nullId = null;
        var objectManager = new Mock<IObjectManager>(MockBehavior.Loose);
        objectManager.Setup(m => m.TryGetId(null, out nullId)).Returns(false);
        var handler = CreateHandler(objectManager.Object);

        var data = new[]
        {
            new ItemRosterElement(new EquipmentElement((ItemObject)null, (ItemModifier)null), 3),
        };

        Assert.False(handler.TryResolveLeftRemainder(data, out _, out var error));
        Assert.Contains("[0/1]", error);
        Assert.Contains("Amount=3", error);
        Assert.Contains("ItemNull=True", error);
    }

    [Fact]
    public void TryResolveLeftRemainder_RejectsUnregisteredItem()
    {
        string unknownId = null;
        var objectManager = new Mock<IObjectManager>(MockBehavior.Loose);
        objectManager.Setup(m => m.TryGetId(It.IsNotNull<object>(), out unknownId)).Returns(false);
        var handler = CreateHandler(objectManager.Object);

        var iron = new ItemObject("iron");
        var data = new[]
        {
            new ItemRosterElement(new EquipmentElement(iron, null), 1),
        };

        Assert.False(handler.TryResolveLeftRemainder(data, out _, out var error));
        Assert.Contains("[0/1]", error);
        Assert.Contains("StringId=iron", error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void ResolveLeftLootIds_ResolvesOccupiedEntriesWithoutLookingUpSpareCapacity(int itemCount)
    {
        var roster = new ItemRoster();
        var objectManager = new Mock<IObjectManager>(MockBehavior.Strict);
        for (int i = 0; i < itemCount; i++)
        {
            var item = new ItemObject($"discard_item_{i}");
            string itemId = $"ItemObject_discard_item_{i}";
            roster.AddToCounts(item, i + 1);
            objectManager.Setup(m => m.TryGetId(item, out itemId)).Returns(true);
        }
        Assert.True(roster._data.Length > roster.Count);
        using var handler = CreateHandler(objectManager.Object);

        var resolved = handler.ResolveLeftLootIds(roster);

        Assert.Equal(itemCount, resolved.Length);
        for (int i = 0; i < itemCount; i++)
        {
            Assert.Equal($"ItemObject_discard_item_{i}", resolved[i].Item1.ItemObjectData.ItemObjectId);
            Assert.Equal(i + 1, resolved[i].Item1.Amount);
            Assert.Equal(i + 1, resolved[i].Item2);
        }
        objectManager.VerifyAll();
    }

    [Fact]
    public void ResolveLeftLootIds_AfterRemoval_PreservesRemainingModifierAndAmount()
    {
        var removed = new ItemObject("grain");
        var shield = new ItemObject("old_horsemans_kite_shield");
        var thick = new ItemModifier();
        var roster = new ItemRoster();
        roster.AddToCounts(removed, 1);
        roster.AddToCounts(new EquipmentElement(shield, thick), 3);
        roster.AddToCounts(removed, -1);
        string shieldId = "ItemObject_old_horsemans_kite_shield";
        string thickId = "ItemModifier_thick";
        var objectManager = new Mock<IObjectManager>(MockBehavior.Strict);
        objectManager.Setup(m => m.TryGetId(shield, out shieldId)).Returns(true);
        objectManager.Setup(m => m.TryGetId(thick, out thickId)).Returns(true);
        using var handler = CreateHandler(objectManager.Object);

        var resolved = Assert.Single(handler.ResolveLeftLootIds(roster));

        Assert.Equal(shieldId, resolved.Item1.ItemObjectData.ItemObjectId);
        Assert.Equal(thickId, resolved.Item1.ItemObjectData.ItemModifierId);
        Assert.False(resolved.Item1.ItemObjectData.ItemModifierNull);
        Assert.Equal(3, resolved.Item1.Amount);
        Assert.Equal(3, resolved.Item2);
        objectManager.VerifyAll();
    }

    [Fact]
    public void ResolveLeftLootIds_UnregisteredOccupiedItem_StillAttemptsResolution()
    {
        var item = new ItemObject("iron");
        var roster = new ItemRoster();
        roster.AddToCounts(item, 1);
        string itemId = null;
        var objectManager = new Mock<IObjectManager>(MockBehavior.Strict);
        objectManager.Setup(m => m.TryGetId(item, out itemId)).Returns(false);
        using var handler = CreateHandler(objectManager.Object);

        Assert.Empty(handler.ResolveLeftLootIds(roster));

        objectManager.Verify(m => m.TryGetId(item, out itemId), Times.Once);
    }

    [Fact]
    public void WarehouseConfirmationPreservesProductionAndUnrelatedStockChanges()
    {
        var grain = new ItemObject("grain");
        var beer = new ItemObject("beer");
        var initial = new[] { new ItemRosterElement(grain, 5) };
        var submitted = new[] { new ItemRosterElement(grain, 3) };
        var live = new[] { new ItemRosterElement(grain, 4), new ItemRosterElement(beer, 3) };

        Assert.True(TradeHandler.TryRebaseWarehouseTransfer(live, initial, submitted, out var items));
        Assert.Equal(2, Assert.Single(items, item => item.EquipmentElement.Item == grain).Amount);
        Assert.Equal(3, Assert.Single(items, item => item.EquipmentElement.Item == beer).Amount);
    }

    [Fact]
    public void WarehouseConfirmationRejectsWithdrawalAfterProductionConsumedTheAvailableStock()
    {
        var grain = new ItemObject("grain");
        var initial = new[] { new ItemRosterElement(grain, 5) };
        var live = new[] { new ItemRosterElement(grain, 2) };

        Assert.False(TradeHandler.TryRebaseWarehouseTransfer(live, initial, null, out var items));
        Assert.Null(items);
    }

    private static TradeHandler CreateHandler(IObjectManager objectManager)
    {
        return new TradeHandler(
            Mock.Of<IInventoryLogicInterface>(),
            Mock.Of<IMessageBroker>(),
            objectManager,
            Mock.Of<INetwork>(),
            Mock.Of<IVillageHostileActionInterface>(),
            new TradeSettlement(),
            Mock.Of<IPlayerManager>(),
            Mock.Of<ISettlementMenuAccess>(),
            Mock.Of<ISessionWorkshopPlayerDataInterface>());
    }
}
