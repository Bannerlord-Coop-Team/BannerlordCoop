using GameInterface.Services.Inventory;
using GameInterface.Services.Inventory.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Inventory;

/// <summary>Checks what a trade keeps and charges when live stock has changed since the screen opened.</summary>
public class TradeSettlementTests
{
    private readonly TradeSettlement tradeSettlement = new();

    [Fact]
    public void Settle_UsesTheKeptQuantitiesForBothRostersAndPrices()
    {
        var shield = new EquipmentElement(new ItemObject("old_horsemans_kite_shield"), null);
        var hides = new EquipmentElement(new ItemObject("hides"), null);
        var partyRoster = new ItemRoster();
        partyRoster.AddToCounts(hides, 2);
        var merchantRoster = new ItemRoster();
        merchantRoster.AddToCounts(shield, 1);

        var initialPartyRoster = new[] { new ItemRosterElement(hides, 5) };
        var submittedPartyRoster = new[] { new ItemRosterElement(shield, 1) };
        var tradedSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        tradedSlots[0] = shield;
        tradedSlots[1] = shield;
        var liveSlots = new EquipmentElement[Equipment.EquipmentSlotLength];
        var heroEquipments = new[] { new HeroTradeEquipment(new[] { tradedSlots }, new[] { liveSlots }) };
        var boughtItems = new List<(ItemRosterElement, int)> { (new ItemRosterElement(shield, 3), 300) };
        var soldItems = new List<(ItemRosterElement, int)> { (new ItemRosterElement(hides, 5), 50) };

        var result = tradeSettlement.Settle(partyRoster, merchantRoster, initialPartyRoster, submittedPartyRoster,
            Array.Empty<ItemRosterElement>(), heroEquipments, boughtItems, soldItems, totalAmount: 250, isTrading: true);

        Assert.Equal(80, result.TotalAmount);
        Assert.Equal(0, AmountOf(result.PartyRosterData, shield));
        Assert.Equal(0, AmountOf(result.PartyRosterData, hides));
        Assert.Single(tradedSlots, slot => slot.IsEqualTo(shield));
        Assert.Equal(0, AmountOf(result.FromRosterData, shield));
        Assert.Equal(2, AmountOf(result.FromRosterData, hides));

        var (purchase, paid) = Assert.Single(result.PurchasedItems);
        Assert.Equal(1, purchase.Amount);
        Assert.Equal(100, paid);
        var (sale, earned) = Assert.Single(result.KeptSales);
        Assert.Equal(2, sale.Amount);
        Assert.Equal(20, earned);
    }

    [Fact]
    public void RebaseInventoryData_StalePlayerRoster_RebasesSubmittedChangesOnAuthoritativeFood()
    {
        var grain = new ItemObject("grain");
        var authoritative = new ItemRoster();
        authoritative.AddToCounts(grain, 8);
        var initial = new ItemRosterElement[] { new(grain, 10) };
        var submitted = new ItemRosterElement[] { new(grain, 7) };

        var rebased = tradeSettlement.RebaseInventoryData(authoritative, initial, submitted, out _);
        Assert.Equal(5, rebased.Single().Amount);
    }

    [Fact]
    public void RebaseInventoryData_EmptyAuthoritativeRoster_AppliesThePurchase()
    {
        var grain = new ItemObject("grain");
        var submitted = new ItemRosterElement[] { new(grain, 1) };

        var rebased = tradeSettlement.RebaseInventoryData(new ItemRoster(), Array.Empty<ItemRosterElement>(), submitted, out _);
        Assert.Equal(1, rebased.Single().Amount);
    }

    [Fact]
    public void RebaseInventoryData_StalePlayerRoster_ClampsDiffThatWouldGoBelowZero()
    {
        var grain = new ItemObject("grain");
        var authoritative = new ItemRoster();
        authoritative.AddToCounts(grain, 2);
        var initial = new ItemRosterElement[] { new(grain, 10) };
        var submitted = new ItemRosterElement[] { new(grain, 0) };

        var rebased = tradeSettlement.RebaseInventoryData(authoritative, initial, submitted, out _);
        Assert.Empty(rebased);
    }

    [Fact]
    public void RebaseInventoryData_EmptyInventoryChangedBeforeDone_PreservesLootAndServerItems()
    {
        var grain = new ItemObject("grain");
        var loot = new ItemObject("shield");
        var server = new ItemRoster();
        server.AddToCounts(grain, 3);
        var submitted = new[] { new ItemRosterElement(loot, 1) };

        var rebased = tradeSettlement.RebaseInventoryData(server, null, submitted, out _);

        Assert.Equal(3, rebased.Single(item => item.EquipmentElement.Item == grain).Amount);
        Assert.Equal(1, rebased.Single(item => item.EquipmentElement.Item == loot).Amount);
        Assert.Equal(3, tradeSettlement.RebaseInventoryData(server, null, null, out _).Single().Amount);
    }

    [Fact]
    public void RebaseInventoryData_EmptySubmittedWireRoster_RemovesOnlyTheInitialItems()
    {
        var grain = new ItemObject("grain");
        var loot = new ItemObject("shield");
        var server = new ItemRoster();
        server.AddToCounts(grain, 3);
        server.AddToCounts(loot, 1);

        var rebased = tradeSettlement.RebaseInventoryData(server,
            new[] { new ItemRosterElement(grain, 3) }, null, out _);

        Assert.Same(loot, rebased.Single().EquipmentElement.Item);
    }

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 534, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 400, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 100, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, NoEquipment(), boughtItems, totalAmount: 100, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, new[] { heroEquipment }, boughtItems, totalAmount: 300, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, heroEquipments, boughtItems, totalAmount: 100, out var keptItems);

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

        int result = tradeSettlement.ReconcilePurchases(merchantRoster, partyRosterData, heroEquipments, boughtItems, totalAmount: 100, out var keptItems);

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

        tradeSettlement.RebaseInventoryData(partyRoster, initialRoster, submittedRoster, out var unremovedItems);
        int result = tradeSettlement.ReconcileSales(unremovedItems, soldItems, totalAmount: -60, out var keptSales);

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

        tradeSettlement.RebaseInventoryData(partyRoster, initialRoster, System.Array.Empty<ItemRosterElement>(), out var unremovedItems);
        int result = tradeSettlement.ReconcileSales(unremovedItems, soldItems, totalAmount: -50, out var keptSales);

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

        var stock = tradeSettlement.ApplyTradeToLiveStock(merchantRoster, keptItems, soldItems);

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

        var stock = tradeSettlement.ApplyTradeToLiveStock(merchantRoster, keptItems, soldItems);

        Assert.DoesNotContain(stock, rosterElement => rosterElement.EquipmentElement.IsEqualTo(new EquipmentElement(shield, null)));
        Assert.Equal(1, AmountOf(stock, new EquipmentElement(shield, thick)));
        Assert.Equal(5, AmountOf(stock, new EquipmentElement(grain, null)));
        Assert.Equal(2, stock.Length);
    }

    private static HeroTradeEquipment[] NoEquipment() => System.Array.Empty<HeroTradeEquipment>();

    private static int AmountOf(IEnumerable<ItemRosterElement> rosterData, EquipmentElement element) =>
        rosterData.Where(e => e.EquipmentElement.IsEqualTo(element)).Sum(e => e.Amount);
}
