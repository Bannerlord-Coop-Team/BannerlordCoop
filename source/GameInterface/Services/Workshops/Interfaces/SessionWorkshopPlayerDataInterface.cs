using Common;
using Common.Logging;
using Common.Network;
using GameInterface.CoopSessionData;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace GameInterface.Services.Workshops.Interfaces;

public interface ISessionWorkshopPlayerDataInterface : IGameAbstraction
{
    void AddNewWarehouseDataIfNeeded(string ownerId, string settlementId);
    void RemoveWarehouseData(string ownerId, string settlementId);
    void AddToWarehouse(string ownerId, string settlementId, EquipmentElement outputItem);
    void RemoveFromWarehouse(string ownerId, string settlementId, EquipmentElement element, int inputCount);
    List<ItemRosterElement> GetWarehouseRoster(string ownerId, string settlementId);
    bool TryGetWarehouseRoster(string ownerId, string settlementId, out ItemRosterElement[] stock);
    bool UpdateWarehouseRoster(string ownerId, string settlementId, ItemRosterElement[] newWarehouseData);
    ItemRosterElement GetItemRosterElementFromData(ItemRosterElementData itemRosterElementData);
    void AddPlayerKeys(string playerHeroId);
    void TransferWarehouseData(Hero oldOwner, Hero newOwner);
}

public class SessionWorkshopPlayerDataInterface : ISessionWorkshopPlayerDataInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<SessionWorkshopPlayerDataInterface>();
    private readonly ICoopSessionProvider coopSessionProvider;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private WorkshopPlayerData WorkshopPlayerData => coopSessionProvider.CoopSession.WorkshopPlayerData;

    public SessionWorkshopPlayerDataInterface(
        ICoopSessionProvider coopSessionProvider,
        IObjectManager objectManager,
        INetwork network)
    {
        this.coopSessionProvider = coopSessionProvider;
        this.objectManager = objectManager;
        this.network = network;
    }

    public void AddNewWarehouseDataIfNeeded(string ownerId, string settlementId)
    {
        if (!IsPlayerHeroIdValid(ownerId)) return;

        AddPlayerKeys(ownerId);

        GameThread.RunSafe(() =>
        {
            var slots = WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId];
            if (slots.Any(slot => slot.Key == settlementId)) return;

            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Value == null)
                {
                    slots[i] = new KeyValuePair<string, List<ItemRosterElementData>>(settlementId, new List<ItemRosterElementData>());
                    return;
                }
            }
        });
    }

    public void RemoveWarehouseData(string ownerId, string settlementId)
    {
        if (!IsPlayerHeroIdValid(ownerId)) return;

        GameThread.RunSafe(() =>
        {
            for (int i = 0; i < WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId].Length; i++)
            {
                if (WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId][i].Key == settlementId)
                {
                    WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId][i] = new KeyValuePair<string, List<ItemRosterElementData>>(null, null);
                    return;
                }
            }
        });
    }

    public void AddToWarehouse(string ownerId, string settlementId, EquipmentElement outputItem)
    {
        if (!IsPlayerHeroIdValid(ownerId)) return;

        if (!objectManager.TryGetIdWithLogging(outputItem.Item, out var outputItemId)) return;

        string itemModifierId = null;
        if (outputItem.ItemModifier != null && !objectManager.TryGetIdWithLogging(outputItem.ItemModifier, out itemModifierId)) return;

        GameThread.RunSafe(() =>
        {
            foreach (var settlementWarehouseRoster in WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId])
            {
                if (settlementWarehouseRoster.Key != settlementId) continue;

                for (int i = 0; i < settlementWarehouseRoster.Value.Count; i++)
                {
                    var elementData = settlementWarehouseRoster.Value[i];

                    if (elementData.ItemObjectData.ItemObjectId == outputItemId &&
                        elementData.ItemObjectData.ItemModifierId == itemModifierId)
                    {
                        // Update existing stored item roster element
                        elementData.Amount += 1;
                        settlementWarehouseRoster.Value[i] = elementData;
                        return;
                    }
                }

                // No existing item roster element was found, add a new one
                settlementWarehouseRoster.Value.Add(new ItemRosterElementData(new(outputItemId, itemModifierId, itemModifierId == null), 1));
            }
        });
    }

    public void RemoveFromWarehouse(string ownerId, string settlementId, EquipmentElement element, int inputCount)
    {
        if (!IsPlayerHeroIdValid(ownerId) ||
            !TryResolveWarehouseElementIds(new ItemRosterElement(element, inputCount), out var input)) return;

        GameThread.RunSafe(() =>
        {
            foreach (var settlementWarehouseRoster in WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId])
            {
                if (settlementWarehouseRoster.Key != settlementId) continue;

                var stock = settlementWarehouseRoster.Value;
                for (int i = 0; i < stock.Count; i++)
                {
                    var entry = stock[i];
                    if (entry.ItemObjectData.ItemObjectId != input.ItemObjectData.ItemObjectId ||
                        entry.ItemObjectData.ItemModifierId != input.ItemObjectData.ItemModifierId) continue;

                    entry.Amount -= inputCount;
                    if (entry.Amount <= 0) stock.RemoveAt(i);
                    else stock[i] = entry;
                    return;
                }
            }
        });
    }

    public List<ItemRosterElement> GetWarehouseRoster(string ownerId, string settlementId)
    {
        if (!IsPlayerHeroIdValid(ownerId)) return new();

        foreach (var settlementWarehouseRoster in WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[ownerId])
        {
            if (settlementWarehouseRoster.Key == settlementId)
            {
                ResolveWarehouseElements(settlementWarehouseRoster.Value, out var rosterElements);
                return rosterElements;
            }
        }
        return new(); // Empty list
    }

    public bool TryGetWarehouseRoster(string ownerId, string settlementId, out ItemRosterElement[] stock)
    {
        stock = null;
        if (!WorkshopPlayerData.PlayerWarehouseRosterPerSettlement.TryGetValue(ownerId, out var slots)) return false;
        foreach (var slot in slots)
        {
            if (slot.Key != settlementId) continue;

            var resolved = new ItemRosterElement[slot.Value.Count];
            for (int i = 0; i < resolved.Length; i++)
            {
                if (!TryResolveWarehouseElement(slot.Value[i], out resolved[i])) return false;
            }
            stock = resolved;
            return true;
        }
        return false;
    }

    // The calling transaction is on the game thread. Resolve the entire replacement
    // before touching the live stock so a failed item resolution never removes items.
    public bool UpdateWarehouseRoster(string ownerId, string settlementId, ItemRosterElement[] newWarehouseData)
    {
        if (!WorkshopPlayerData.PlayerWarehouseRosterPerSettlement.TryGetValue(ownerId, out var slots)) return false;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Key != settlementId) continue;

            var stock = new List<ItemRosterElementData>(newWarehouseData.Length);
            foreach (var item in newWarehouseData)
            {
                if (!TryResolveWarehouseElementIds(item, out var elementData)) return false;
                stock.Add(elementData);
            }
            slots[i] = new KeyValuePair<string, List<ItemRosterElementData>>(settlementId, stock);
            return true;
        }
        return false;
    }

    public void AddPlayerKeys(string playerHeroId)
    {
        GameThread.RunSafe(() =>
        {
            if (WorkshopPlayerData == null)
            {
                Logger.Error("WorkshopPlayerData was null");
                return;
            }

            // A player can own up to MaximumWorkshopsPlayerCanHave workshops (patched to the map-wide
            // workshop count), so the vanilla-derived MaxClanTier + 1 slot count silently dropped
            // warehouse data for the settlements past that cap.
            int slotCapacity = Math.Max(
                Campaign.Current.Models.ClanTierModel.MaxClanTier + 1,
                Campaign.Current.Models.WorkshopModel.MaximumWorkshopsPlayerCanHave);

            if (!WorkshopPlayerData.PlayerWarehouseRosterPerSettlement.TryGetValue(playerHeroId, out var slots))
            {
                WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[playerHeroId] = new KeyValuePair<string, List<ItemRosterElementData>>[slotCapacity];
                return;
            }

            if (slots.Length < slotCapacity)
            {
                var grownSlots = new KeyValuePair<string, List<ItemRosterElementData>>[slotCapacity];
                Array.Copy(slots, grownSlots, slots.Length);
                WorkshopPlayerData.PlayerWarehouseRosterPerSettlement[playerHeroId] = grownSlots;
            }
        });
    }

    public ItemRosterElement GetItemRosterElementFromData(ItemRosterElementData itemRosterElementData)
    {
        TryResolveWarehouseElement(itemRosterElementData, out var result);
        return result;
    }

    public void TransferWarehouseData(Hero oldOwner, Hero newOwner)
    {
        GameThread.RunSafe(() =>
        {
            if (oldOwner == newOwner) return;
            if (!objectManager.TryGetIdWithLogging(oldOwner, out var oldOwnerId)) return;
            if (!objectManager.TryGetIdWithLogging(newOwner, out var newOwnerId)) return;

            var warehouses = WorkshopPlayerData.PlayerWarehouseRosterPerSettlement;
            if (!warehouses.TryGetValue(oldOwnerId, out var oldSlots)) return;

            foreach (var source in oldSlots)
            {
                if (source.Key == null || source.Value == null) continue;

                AddNewWarehouseDataIfNeeded(newOwnerId, source.Key);
                var targetWarehouse = warehouses[newOwnerId].First(warehouse => warehouse.Key == source.Key).Value;
                var mergedRoster = targetWarehouse.Concat(source.Value)
                    .GroupBy(item => item.ItemObjectData)
                    .Select(group => new ItemRosterElementData(group.Key, group.Sum(item => item.Amount)))
                    .ToArray();

                targetWarehouse.Clear();
                targetWarehouse.AddRange(mergedRoster);
                RemoveWarehouseData(oldOwnerId, source.Key);

                network.SendAll(new TransferWarehouseRoster(oldOwnerId, newOwnerId, source.Key, mergedRoster));
            }
        });
    }

    private bool TryResolveWarehouseElementIds(ItemRosterElement itemRosterElement, out ItemRosterElementData itemRosterElementData)
    {
        itemRosterElementData = new();

        if (!objectManager.TryGetIdWithLogging(itemRosterElement.EquipmentElement.Item, out var itemObjectId)) return false;

        string itemModifierId = null;
        bool itemModifierNull = itemRosterElement.EquipmentElement.ItemModifier == null;
        if (!itemModifierNull && !objectManager.TryGetIdWithLogging(itemRosterElement.EquipmentElement.ItemModifier, out itemModifierId)) return false;
        
        itemRosterElementData = new(new(itemObjectId, itemModifierId, itemModifierNull), itemRosterElement.Amount);
        return true;
    }

    private bool TryResolveWarehouseElement(ItemRosterElementData itemRosterElementData, out ItemRosterElement itemRosterElement)
    {
        itemRosterElement = new();

        if (!objectManager.TryGetObjectWithLogging<ItemObject>(itemRosterElementData.ItemObjectData.ItemObjectId, out var itemObject)) return false;

        ItemModifier itemModifier = null;
        if (!itemRosterElementData.ItemObjectData.ItemModifierNull && !objectManager.TryGetObjectWithLogging<ItemModifier>(itemRosterElementData.ItemObjectData.ItemModifierId, out itemModifier)) return false;

        itemRosterElement = new ItemRosterElement(itemObject, itemRosterElementData.Amount, itemModifier);
        return true;
    }

    private void ResolveWarehouseElements(List<ItemRosterElementData> serverWarehouseData, out List<ItemRosterElement> resolvedRosterElements)
    {
        resolvedRosterElements = new();
        foreach (var element in serverWarehouseData)
        {
            if (!TryResolveWarehouseElement(element, out var resolvedElement))
            {
                Logger.Warning($"Failed to resolve warehouse element for item {element.ItemObjectData.ItemObjectId}");
                continue;
            }
            resolvedRosterElements.Add(resolvedElement);
        }
    }

    private bool IsPlayerHeroIdValid(string playerHeroId)
    {
        return objectManager.TryGetObjectWithLogging(playerHeroId, out Hero _);
    }
}
