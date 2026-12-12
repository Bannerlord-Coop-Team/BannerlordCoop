using Common.Logging;
using GameInterface.Services.Inventory.Data;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory;

/// <summary>Settles a submitted trade against the current party and merchant rosters.</summary>
internal interface ITradeSettlement
{
    ItemRosterElement[] RebaseInventoryData(
        ItemRoster authoritativeRoster,
        ItemRosterElement[] initialRoster,
        ItemRosterElement[] submittedRoster,
        out List<ItemRosterElement> unremovedItems);

    int ReconcilePurchases(
        ItemRoster merchantRoster,
        ItemRosterElement[] partyRosterData,
        IEnumerable<HeroTradeEquipment> heroEquipments,
        List<(ItemRosterElement, int)> boughtItems,
        int totalAmount,
        out List<ItemRosterElement> keptItems);

    List<(ItemRosterElement, int)> GetKeptPurchases(
        List<(ItemRosterElement, int)> boughtItems,
        List<ItemRosterElement> keptItems);

    int ReconcileSales(
        List<ItemRosterElement> unremovedItems,
        List<(ItemRosterElement, int)> soldItems,
        int totalAmount,
        out List<(ItemRosterElement, int)> keptSales);

    ItemRosterElement[] ApplyTradeToLiveStock(
        ItemRoster merchantRoster,
        IEnumerable<ItemRosterElement> keptItems,
        IEnumerable<(ItemRosterElement, int)> soldItems);
}

/// <inheritdoc cref="ITradeSettlement"/>
internal sealed class TradeSettlement : ITradeSettlement
{
    private static readonly ILogger logger = LogManager.GetLogger<TradeSettlement>();

    /// <summary>
    /// Applies the screen's roster changes to the live roster. Outputs, per element, how much of the screen's removal
    /// the live roster no longer held.
    /// </summary>
    public ItemRosterElement[] RebaseInventoryData(
        ItemRoster authoritativeRoster,
        ItemRosterElement[] initialRoster,
        ItemRosterElement[] submittedRoster,
        out List<ItemRosterElement> unremovedItems)
    {
        unremovedItems = new List<ItemRosterElement>();
        initialRoster ??= Array.Empty<ItemRosterElement>();
        submittedRoster ??= Array.Empty<ItemRosterElement>();
        var elements = new List<EquipmentElement>();
        AddUniqueElements(elements, initialRoster);
        AddUniqueElements(elements, submittedRoster);

        // ItemRoster(ItemRoster) sizes its array to Count, and an empty copy can never grow
        var rebased = new ItemRoster();
        rebased.Add(authoritativeRoster);
        foreach (var element in elements)
        {
            long delta = (long)FindAmount(submittedRoster, element) - FindAmount(initialRoster, element);
            int current = FindAmount(rebased, element);
            long wanted = current + delta;
            if (wanted < 0) unremovedItems.Add(new ItemRosterElement(element, (int)Math.Min(int.MaxValue, -wanted)));
            int final = (int)Math.Max(0L, Math.Min(int.MaxValue, wanted));
            if (final != current) rebased.AddToCounts(element, final - current);
        }
        return rebased.ToArray();
    }

    private static void AddUniqueElements(List<EquipmentElement> elements, IEnumerable<ItemRosterElement> roster)
    {
        foreach (var item in roster)
        {
            var element = item.EquipmentElement;
            if (element.Item == null || elements.Any(existing => SameElement(existing, element))) continue;
            elements.Add(element);
        }
    }

    private static int FindAmount(IEnumerable<ItemRosterElement> roster, EquipmentElement element)
    {
        foreach (var item in roster)
        {
            if (SameElement(item.EquipmentElement, element)) return item.Amount;
        }
        return 0;
    }

    private static bool SameElement(EquipmentElement left, EquipmentElement right)
        => left.Item == right.Item && left.ItemModifier == right.ItemModifier;

    /// <summary>
    /// Takes any purchased quantity the merchant can no longer supply back out of the party roster data, then the
    /// slots that gained it this trade, and refunds the prorated cost of what was taken back. Outputs each purchase's kept quantity.
    /// </summary>
    public int ReconcilePurchases(
        ItemRoster merchantRoster,
        ItemRosterElement[] partyRosterData,
        IEnumerable<HeroTradeEquipment> heroEquipments,
        List<(ItemRosterElement, int)> boughtItems,
        int totalAmount,
        out List<ItemRosterElement> keptItems)
    {
        keptItems = new List<ItemRosterElement>();

        foreach (var boughtItem in boughtItems)
        {
            var element = boughtItem.Item1.EquipmentElement;
            int amount = boughtItem.Item1.Amount;
            int elementIndex = merchantRoster.FindIndexOfElement(element);
            int available = elementIndex >= 0 ? merchantRoster.GetElementNumber(elementIndex) : 0;
            int shortfall = System.Math.Max(amount - available, 0);

            int removed = TakeFromRosterData(partyRosterData, element, shortfall);
            removed += TakeFromEquipment(heroEquipments, element, shortfall - removed);

            if (removed < shortfall)
            {
                logger.Warning("Trade kept {Missing} {Item} the merchant could not supply because they could not be taken back",
                    shortfall - removed, element.Item?.StringId);
            }

            totalAmount -= GetProratedPrice(boughtItem.Item2, removed, amount);

            var kept = boughtItem.Item1;
            kept.Amount = amount - removed;
            keptItems.Add(kept);
        }

        return totalAmount;
    }

    // Each purchase at the quantity the merchant could still supply, with its share of the price
    public List<(ItemRosterElement, int)> GetKeptPurchases(
        List<(ItemRosterElement, int)> boughtItems,
        List<ItemRosterElement> keptItems)
    {
        var purchases = new List<(ItemRosterElement, int)>();

        for (int i = 0; i < keptItems.Count; i++)
        {
            var (bought, price) = boughtItems[i];
            var kept = keptItems[i];
            if (kept.Amount <= 0) continue;

            purchases.Add((kept, price - GetProratedPrice(price, bought.Amount - kept.Amount, bought.Amount)));
        }

        return purchases;
    }

    /// <summary>
    /// Cuts each sale by what <see cref="RebaseInventoryData"/> could not remove from the party roster, and adds the
    /// unpaid share of its price back to the total the hero pays, which is negative when the hero is paid.
    /// Outputs each sale that is kept, at its kept quantity and price.
    /// </summary>
    public int ReconcileSales(
        List<ItemRosterElement> unremovedItems,
        List<(ItemRosterElement, int)> soldItems,
        int totalAmount,
        out List<(ItemRosterElement, int)> keptSales)
    {
        keptSales = new List<(ItemRosterElement, int)>();

        foreach (var (sold, price) in soldItems)
        {
            var element = sold.EquipmentElement;
            int amount = sold.Amount;
            int kept = Math.Max(0, amount - FindAmount(unremovedItems, element));
            if (kept < amount)
            {
                logger.Warning("Sale of {Amount} {Item} cut to {Kept}, the party no longer had the rest",
                    amount, element.Item?.StringId, kept);
            }

            int unpaid = GetProratedPrice(price, amount - kept, amount);
            totalAmount += unpaid;
            if (kept <= 0) continue;

            var keptSale = sold;
            keptSale.Amount = kept;
            keptSales.Add((keptSale, price - unpaid));
        }

        return totalAmount;
    }

    // `price` scaled to `quantity` out of `amount`, shared by the gold and the exchange event so both agree
    private static int GetProratedPrice(int price, int quantity, int amount)
    {
        if (quantity <= 0 || amount <= 0) return 0;

        return (int)((long)price * quantity / amount);
    }

    /// <summary>
    /// Builds the merchant stock from the live roster with this trade's kept purchases removed and its sales added,
    /// so trades other players made since the client's snapshot are kept.
    /// </summary>
    public ItemRosterElement[] ApplyTradeToLiveStock(
        ItemRoster merchantRoster,
        IEnumerable<ItemRosterElement> keptItems,
        IEnumerable<(ItemRosterElement, int)> soldItems)
    {
        var stock = merchantRoster.Where(rosterElement => rosterElement.Amount > 0).ToList();

        foreach (var kept in keptItems) AddToStock(stock, kept.EquipmentElement, -kept.Amount);
        foreach (var (sold, _) in soldItems) AddToStock(stock, sold.EquipmentElement, sold.Amount);

        return stock.Where(rosterElement => rosterElement.Amount > 0).ToArray();
    }

    // Changes the amount of an element in the stock list without going below zero
    private static void AddToStock(List<ItemRosterElement> stock, EquipmentElement element, int amount)
    {
        int index = stock.FindIndex(rosterElement => rosterElement.EquipmentElement.IsEqualTo(element));
        if (index < 0)
        {
            if (amount > 0) stock.Add(new ItemRosterElement(element, amount));
            return;
        }

        var updated = stock[index];
        updated.Amount = System.Math.Max(updated.Amount + amount, 0);
        stock[index] = updated;
    }

    // Removes up to amount of the element from the roster data and returns how many were removed
    private static int TakeFromRosterData(ItemRosterElement[] rosterData, EquipmentElement element, int amount)
    {
        if (rosterData == null || amount <= 0) return 0;

        int index = System.Array.FindIndex(rosterData, rosterElement => rosterElement.EquipmentElement.IsEqualTo(element));
        if (index < 0) return 0;

        int removed = System.Math.Min(amount, System.Math.Max(rosterData[index].Amount, 0));
        rosterData[index].Amount -= removed;
        return removed;
    }

    // Empties up to amount of equipment slots that gained the element during this trade and returns how many were emptied
    private static int TakeFromEquipment(IEnumerable<HeroTradeEquipment> heroEquipments, EquipmentElement element, int amount)
    {
        if (heroEquipments == null || amount <= 0) return 0;

        int removed = 0;
        foreach (var heroEquipment in heroEquipments)
        {
            removed += heroEquipment.TakeGained(element, amount - removed);
        }

        return removed;
    }
}
