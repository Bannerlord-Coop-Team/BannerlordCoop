using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Inventory.Handlers;
using GameInterface.Services.Inventory.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Villages.Interfaces;
using Moq;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Inventory.Handlers;

public class TradeHandlerTests
{
    [Fact]
    public void ReconcilePurchases_NoShortfall_WhenExactModifierStockCoversPurchase()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");
        var thick = new ItemModifier();

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, thick), 1);
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 4);

        var partyRosterData = new[]
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 2)
        };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 2), 534)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 534, out var keptItems);

        Assert.Equal(534, result);
        Assert.Equal(2, partyRosterData[0].Amount);
        Assert.Equal(2, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_ProratesRefund_OnGenuineShortfall()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 1);

        var partyRosterData = new[]
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 4)
        };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 4), 400)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 400, out var keptItems);

        // 1 of 4 available: 3 short, refunded at 100 each, so only 100 is paid and 1 is kept
        Assert.Equal(100, result);
        Assert.Equal(1, partyRosterData[0].Amount);
        Assert.Equal(1, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_NoRefund_WhenShortfallIsNowhereToBeFound()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 3);

        // The bought shields are in neither the party roster nor any equipment slot
        var partyRosterData = new[] { default(ItemRosterElement) };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 5), 100)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 100, out var keptItems);

        Assert.Equal(100, result);
        Assert.Equal(0, partyRosterData[0].Amount);
        Assert.Equal(5, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_RefundsOnlyWhatThePartyStillHolds()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 3);

        var partyRosterData = new[]
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 1)
        };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 5), 100)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 100, out var keptItems);

        // 2 short but the party only holds 1: that 1 is taken back and 20 is refunded
        Assert.Equal(80, result);
        Assert.Equal(0, partyRosterData[0].Amount);
        Assert.Equal(4, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_TakesShortfallBackFromEquipment_WhenBoughtStraightIntoASlot()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");
        var sword = new ItemObject("sword");

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 1);

        // 1 bought shield went to the party roster and 2 were equipped, but the merchant only has 1 left
        var partyRosterData = new[]
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 1)
        };
        var battleSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        battleSlots[0] = new EquipmentElement(sword, null);
        battleSlots[1] = new EquipmentElement(shield, null);
        var civilianSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        civilianSlots[1] = new EquipmentElement(shield, null);
        var preTradeBattleSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        preTradeBattleSlots[0] = new EquipmentElement(sword, null);
        var preTradeCivilianSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        var heroEquipment = new HeroTradeEquipment(new[] { battleSlots, civilianSlots }, new[] { preTradeBattleSlots, preTradeCivilianSlots });

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 3), 300)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, new[] { heroEquipment }, boughtItems, totalAmount: 300, out var keptItems);

        // 2 short: 1 comes out of the party roster and 1 out of the first equipped slot
        Assert.Equal(100, result);
        Assert.Equal(0, partyRosterData[0].Amount);
        Assert.True(battleSlots[1].IsEmpty);
        Assert.True(civilianSlots[1].IsEqualTo(new EquipmentElement(shield, null)));
        Assert.True(battleSlots[0].IsEqualTo(new EquipmentElement(sword, null)));
        Assert.Equal(1, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_LeavesAnotherHerosPreTradeItem_WhenTakingBackFromEquipment()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");

        // Merchant had nothing left, the party roster has no shield, hero A already owned one and hero B equipped the bought one
        var merchantRoster = new ItemRoster();
        var partyRosterData = new[] { default(ItemRosterElement) };

        var heroASlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        heroASlots[1] = new EquipmentElement(shield, null);
        var heroAPreTradeSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        heroAPreTradeSlots[1] = new EquipmentElement(shield, null);
        var heroBSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        heroBSlots[1] = new EquipmentElement(shield, null);
        var heroBPreTradeSlots = new EquipmentElement[Equipment.EquipmentSlotLength];

        var heroEquipments = new[]
        {
            new HeroTradeEquipment(new[] { heroASlots }, new[] { heroAPreTradeSlots }),
            new HeroTradeEquipment(new[] { heroBSlots }, new[] { heroBPreTradeSlots })
        };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 1), 100)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, heroEquipments, boughtItems, totalAmount: 100, out var keptItems);

        Assert.Equal(0, result);
        Assert.True(heroASlots[1].IsEqualTo(new EquipmentElement(shield, null)));
        Assert.True(heroBSlots[1].IsEmpty);
        Assert.Equal(0, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcilePurchases_NoRefund_WhenOnlyPreTradeEquipmentHoldsTheItem()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");

        var merchantRoster = new ItemRoster();
        var partyRosterData = new[] { default(ItemRosterElement) };

        // The hero moved an owned shield between slots, so the slot that changed did not gain a new shield
        var tradedSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        tradedSlots[2] = new EquipmentElement(shield, null);
        var preTradeSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        preTradeSlots[1] = new EquipmentElement(shield, null);
        var heroEquipments = new[] { new HeroTradeEquipment(new[] { tradedSlots }, new[] { preTradeSlots }) };

        var boughtItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(shield, null), 1), 100)
        };

        int result = TradeHandler.ReconcilePurchases(merchantRoster, partyRosterData, heroEquipments, boughtItems, totalAmount: 100, out var keptItems);

        Assert.Equal(100, result);
        Assert.True(tradedSlots[2].IsEqualTo(new EquipmentElement(shield, null)));
        Assert.Equal(1, AmountOf(keptItems, new EquipmentElement(shield, null)));
    }

    [Fact]
    public void ReconcileSales_KeepsSellingMeatSlaughteredOnTheScreen()
    {
        var sheep = new ItemObject("sheep");
        var meat = new ItemObject("meat");

        // Slaughter puts the meat straight into the screen's roster, so neither the opening nor the live roster has it
        var partyRoster = new ItemRoster();
        partyRoster.AddToCounts(new EquipmentElement(sheep, null), 2);
        var initialRoster = new[] { new ItemRosterElement(new EquipmentElement(sheep, null), 2) };
        var submittedRoster = new[] { new ItemRosterElement(new EquipmentElement(sheep, null), 1) };

        var soldItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(meat, null), 2), 60)
        };

        TradeHandler.RebaseInventoryData(partyRoster, initialRoster, submittedRoster, out var unremovedItems);
        int result = TradeHandler.ReconcileSales(unremovedItems, soldItems, totalAmount: -60, out var keptSales);

        Assert.Equal(-60, result);
        var (kept, price) = Assert.Single(keptSales);
        Assert.Equal(2, kept.Amount);
        Assert.Equal(60, price);
    }

    [Fact]
    public void ReconcileSales_PaysOnlyForWhatThePartyStillHad()
    {
        var hides = new ItemObject("hides");

        // An earlier sale of 3 already applied, but the screen still sells all 5
        var partyRoster = new ItemRoster();
        partyRoster.AddToCounts(new EquipmentElement(hides, null), 2);
        var initialRoster = new[] { new ItemRosterElement(new EquipmentElement(hides, null), 5) };

        var soldItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(hides, null), 5), 50)
        };

        TradeHandler.RebaseInventoryData(partyRoster, initialRoster, System.Array.Empty<ItemRosterElement>(), out var unremovedItems);
        int result = TradeHandler.ReconcileSales(unremovedItems, soldItems, totalAmount: -50, out var keptSales);

        Assert.Equal(-20, result);
        var (kept, price) = Assert.Single(keptSales);
        Assert.Equal(2, kept.Amount);
        Assert.Equal(20, price);
    }

    [Fact]
    public void ApplyTradeToLiveStock_KeepsWhatOtherPlayersTradedSinceTheSnapshot()
    {
        var grain = new ItemObject("grain");
        var shield = new ItemObject("old_horsemans_kite_shield");
        var iron = new ItemObject("iron");

        // Live stock after another player sold 2 grain and bought 2 shields
        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(grain, null), 12);
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 3);
        merchantRoster.AddToCounts(new EquipmentElement(iron, null), 6);

        var keptItems = new List<ItemRosterElement>
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 1)
        };
        var soldItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(grain, null), 4), 40)
        };

        var stock = TradeHandler.ApplyTradeToLiveStock(merchantRoster, keptItems, soldItems);

        Assert.Equal(16, AmountOf(stock, new EquipmentElement(grain, null)));
        Assert.Equal(2, AmountOf(stock, new EquipmentElement(shield, null)));
        Assert.Equal(6, AmountOf(stock, new EquipmentElement(iron, null)));
    }

    [Fact]
    public void ApplyTradeToLiveStock_AddsSoldItemsAndDropsSoldOutEntries()
    {
        var shield = new ItemObject("old_horsemans_kite_shield");
        var thick = new ItemModifier();
        var grain = new ItemObject("grain");

        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(new EquipmentElement(shield, null), 2);
        merchantRoster.AddToCounts(new EquipmentElement(shield, thick), 1);

        var keptItems = new List<ItemRosterElement>
        {
            new ItemRosterElement(new EquipmentElement(shield, null), 2)
        };
        var soldItems = new List<(ItemRosterElement, int)>
        {
            (new ItemRosterElement(new EquipmentElement(grain, null), 5), 50)
        };

        var stock = TradeHandler.ApplyTradeToLiveStock(merchantRoster, keptItems, soldItems);

        Assert.DoesNotContain(stock, rosterElement => rosterElement.EquipmentElement.IsEqualTo(new EquipmentElement(shield, null)));
        Assert.Equal(1, AmountOf(stock, new EquipmentElement(shield, thick)));
        Assert.Equal(5, AmountOf(stock, new EquipmentElement(grain, null)));
        Assert.Equal(2, stock.Length);
    }

    private static HeroTradeEquipment[] NoEquipment() => System.Array.Empty<HeroTradeEquipment>();

    private static int AmountOf(IEnumerable<ItemRosterElement> rosterData, EquipmentElement element) =>
        rosterData.Where(e => e.EquipmentElement.IsEqualTo(element)).Sum(e => e.Amount);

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

    private static TradeHandler CreateHandler(IObjectManager objectManager)
    {
        return new TradeHandler(
            Mock.Of<IInventoryLogicInterface>(),
            Mock.Of<IMessageBroker>(),
            objectManager,
            Mock.Of<INetwork>(),
            Mock.Of<IVillageHostileActionInterface>());
    }
}
