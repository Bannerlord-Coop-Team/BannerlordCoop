using Common;
using GameInterface.Services.ItemRosters.Messages;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.Util;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Inventory.Interfaces;
using GameInterface.Services.Inventory.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Services.Workshops.Messages;
using Helpers;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory.Handlers;

internal class TradeHandler : IHandler
{
    private static readonly ILogger logger = LogManager.GetLogger<TradeHandler>();

    private readonly IInventoryLogicInterface inventoryLogicInterface;
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IVillageHostileActionInterface villageHostileActionInterface;
    private readonly ITradeSettlement tradeSettlement;
    private readonly ISendCoalescer sendCoalescer;
    private bool warnedMissingCoalescer;

    public TradeHandler(
        IInventoryLogicInterface inventoryLogicInterface,
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IVillageHostileActionInterface villageHostileActionInterface,
        ITradeSettlement tradeSettlement,
        ISendCoalescer sendCoalescer = null)
    {
        this.inventoryLogicInterface = inventoryLogicInterface;
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.villageHostileActionInterface = villageHostileActionInterface;
        this.tradeSettlement = tradeSettlement;
        this.sendCoalescer = sendCoalescer;

        messageBroker.Subscribe<TradeAttempted>(Handle_TradeAttempted);
        messageBroker.Subscribe<CompleteTrade>(Handle_CompleteTrade);
        messageBroker.Subscribe<NetworkTradeCompleted>(Handle_TradeCompleted);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<TradeAttempted>(Handle_TradeAttempted);
        messageBroker.Unsubscribe<CompleteTrade>(Handle_CompleteTrade);
        messageBroker.Unsubscribe<NetworkTradeCompleted>(Handle_TradeCompleted);
    }

    private void Handle_TradeAttempted(MessagePayload<TradeAttempted> payload)
    {
        var what = payload.What;

        var isManagingWarehouse = what.InventoryMode == InventoryScreenHelper.InventoryMode.Warehouse;

        // Don't update warehouse rosters directly if managing a warehouse, server uses CoopSession.WorkshopPlayerData
        // Not all left rosters need to be managed by server so no need to check result of resolving it
        // e.g. Discarding items in default inventory screen only needs to save the right roster
        // Don't need to log the check here, from roster can not resolve legimately
        string fromRosterId = null;
        if (!isManagingWarehouse) objectManager.TryGetId(what.FromRoster, out fromRosterId);

        if (!objectManager.TryGetIdWithLogging(what.ToRoster, out var toRosterId)) return;
        if (!objectManager.TryGetIdWithLogging(what.Hero, out var heroId)) return;
        if (!objectManager.TryGetIdWithLogging(what.OwnerParty, out var ownerPartyId)) return;

        // CurrentMobileParty can be already destroyed when this logic runs. Attempt to get an id without logging
        objectManager.TryGetId(what.CurrentMobileParty, out var currentMobilePartyId);

        string currentSettlementComponentId = null;
        if (what.CurrentSettlementComponent is not null && 
            !objectManager.TryGetIdWithLogging(what.CurrentSettlementComponent, out currentSettlementComponentId)) return;

        var boughtItems = ResolveTradeItemIds(what.BoughtItems);
        var soldItems = ResolveTradeItemIds(what.SoldItems);
        (ItemRosterElementData, int)[] transactionSoldItems = null;

        if (what.CanGainXpFromDiscarding)
        {
            transactionSoldItems = soldItems;
            soldItems = ResolveLeftLootIds(what.FromRoster);
        }

        var characterIdEquipmentsData = ResolveCharacterIdEquipmentsData(what.OwnerParty, what.InitialCharacterEquipment);

        var message = new CompleteTrade(
            fromRosterId,
            fromRosterId is null,
            toRosterId,
            what.FromRoster._data,
            what.ToRoster._data,
            characterIdEquipmentsData,
            what.IsTrading,
            what.CanGainXpFromDiscarding,
            isManagingWarehouse,
            heroId,
            what.TotalAmount,
            what.MerchantGold,
            ownerPartyId,
            currentMobilePartyId,
            currentSettlementComponentId is null,
            currentSettlementComponentId,
            boughtItems,
            soldItems,
            what.ForceTransferId,
            what.InitialPlayerRoster,
            transactionSoldItems
        );

        network.SendAll(message);
    }

    private void Handle_CompleteTrade(MessagePayload<CompleteTrade> payload)
    {
        var message = payload.What;
        var peer = payload.Who as NetPeer;

        GameThread.RunSafe(() =>
        {
            ItemRoster fromRoster = null;
            if (!message.IsFromItemRosterNull && !objectManager.TryGetObjectWithLogging<ItemRoster>(message.FromItemRosterId, out fromRoster)) return;

            if (!objectManager.TryGetObjectWithLogging<ItemRoster>(message.ToItemRosterId, out var toRoster)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(message.HeroId, out var hero)) return;

            SettlementComponent currentSettlementComponent = null;
            if (!message.IsSettlementComponentNull &&
                !objectManager.TryGetObjectWithLogging<SettlementComponent>(message.CurrentSettlementComponentId, out currentSettlementComponent)) return;

            MobileParty currentMobileParty = null;
            if (message.CurrentMobilePartyId != null && !objectManager.TryGetObjectWithLogging<MobileParty>(message.CurrentMobilePartyId, out currentMobileParty)) return;

            var toItemRosterData = tradeSettlement.RebaseInventoryData(
                toRoster, message.InitialPlayerRoster, message.ToItemRosterData, out var unremovedItems);

            var boughtItems = ResolveTradeItems(message.BoughtItems);
            var soldItems = ResolveTradeItems(message.SoldItems);

            if (ModInformation.IsServer && !message.IsTrading)
            {
                if (message.ForceTransferId != null)
                {
                    if (!TryValidateForceTransfer(message, peer))
                    {
                        logger.Debug("Force transfer trade rejected, no inventory exchange event sent (Party={PartyId})", message.OwnerPartyId);
                        return;
                    }
                }
                else if (villageHostileActionInterface.HasPendingForceTransferForParty(message.OwnerPartyId))
                {
                    // Attribution missed (see ForceTransferScreenTracker): the cap cannot
                    // be enforced on this commit. Logged so live runs prove attribution
                    // works; still applied under the trusted-client model.
                    logger.Warning(
                        "ForceTransfer loot commit without attribution while a pool is pending (Party={PartyId})",
                        message.OwnerPartyId);
                }
            }

            var fromItemRosterData = message.FromItemRosterData;
            var totalAmount = message.TotalAmount;
            var merchantGold = message.MerchantGold;
            var purchasedItems = boughtItems;
            var keptSales = soldItems;

            // Undo any purchases that are no longer present in the roster
            // When looting, taken items are treated as bought items
            if (fromRoster != null)
            {
                var heroEquipments = GetHeroTradeEquipments(message.CharacterIdEquipmentsData);
                totalAmount = tradeSettlement.ReconcilePurchases(fromRoster, toItemRosterData, heroEquipments, boughtItems, totalAmount, out var keptItems);
                purchasedItems = tradeSettlement.GetKeptPurchases(boughtItems, keptItems);

                if (message.IsTrading)
                {
                    // A screen that hasn't seen the player's last sale yet, like during a join, offers the same items again
                    totalAmount = tradeSettlement.ReconcileSales(unremovedItems, soldItems, totalAmount, out keptSales);

                    // Merchants are shared, the client's snapshot misses what other players traded since it was taken
                    fromItemRosterData = tradeSettlement.ApplyTradeToLiveStock(fromRoster, keptItems, keptSales);
                }
            }

            if (message.IsTrading)
            {
                if (hero.Gold - totalAmount < 0)
                {
                    // Vanilla's done logic refuses this too, the screen's gold was stale
                    logger.Warning("Trade refused, {HeroId} owes {TotalAmount} with {Gold} gold", message.HeroId, totalAmount, hero.Gold);
                    if (peer != null) network.Send(peer, new SendInformationMessage("You don't have enough money for that trade."));
                    return;
                }

                merchantGold = GetLiveMerchantGold(currentSettlementComponent, currentMobileParty, merchantGold);
            }

            ResolveCharacterEquipmentsData(message.CharacterIdEquipmentsData, out var characterEquipmentsData);

            // Update rosters with new data
            if (toRoster != null) inventoryLogicInterface.UpdateRosterWithData(toRoster, toItemRosterData);
            if (fromRoster != null) inventoryLogicInterface.UpdateRosterWithData(fromRoster, fromItemRosterData);
            else if (message.IsManagingWarehouse)
            {
                // Manage warehouse rosters separately as they involve more complicated logic
                MessageBroker.Instance.Publish(this, new WarehouseRosterManaged(payload.Who as NetPeer, hero, currentSettlementComponent.Settlement, fromItemRosterData));
            }

            // Update hero equipment with new data
            inventoryLogicInterface.UpdateEquipmentWithData(characterEquipmentsData);

            inventoryLogicInterface.ApplyDoneLogic(
                fromRoster,
                toRoster,
                message.IsTrading,
                message.CanGainXpFromDiscarding,
                hero,
                totalAmount,
                merchantGold,
                currentMobileParty,
                currentSettlementComponent,
                purchasedItems,
                keptSales
            );

            var exchangedSoldItems = message.CanGainXpFromDiscarding ? ResolveTradeItems(message.TransactionSoldItems) : keptSales;
            SendTradeCompleted(peer, toRoster, hero, purchasedItems, exchangedSoldItems, message.IsTrading);
        });
    }

    /// <summary>
    /// Vanilla's done logic, which Coop's patch skips, raises the player inventory exchange event on the player's game.
    /// The trader's roster and gold updates are sent first, so listeners that recount the roster see the trade.
    /// </summary>
    private void SendTradeCompleted(
        NetPeer peer,
        ItemRoster toRoster,
        Hero hero,
        List<(ItemRosterElement, int)> purchasedItems,
        List<(ItemRosterElement, int)> soldItems,
        bool isTrading)
    {
        if (peer == null)
        {
            logger.Warning("Trade applied without a sending peer, no inventory exchange event sent");
            return;
        }

        if (sendCoalescer == null)
        {
            if (!warnedMissingCoalescer)
                logger.Warning("No send coalescer, the inventory exchange event may reach the trader before the roster update");
            warnedMissingCoalescer = true;
        }
        else
        {
            if (objectManager.TryGetHandle(toRoster, out var rosterHandle)) sendCoalescer.FlushInstance(rosterHandle, network);
            else logger.Debug("Trader roster has no network handle, its update was not flushed before the inventory exchange event");

            if (objectManager.TryGetHandle(hero, out var heroHandle)) sendCoalescer.FlushInstance(heroHandle, network);
            else logger.Debug("Trader hero has no network handle, its gold was not flushed before the inventory exchange event");
        }

        network.Send(peer, new NetworkTradeCompleted(
            ResolveTradeItemIds(purchasedItems),
            ResolveTradeItemIds(soldItems),
            isTrading));
    }

    private void Handle_TradeCompleted(MessagePayload<NetworkTradeCompleted> payload)
    {
        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            var purchasedItems = ResolveTradeItems(message.PurchasedItems);
            var soldItems = ResolveTradeItems(message.SoldItems);

            CampaignEventDispatcher.Instance.OnPlayerInventoryExchange(purchasedItems, soldItems, message.IsTrading);
        });
    }

    private bool TryValidateForceTransfer(CompleteTrade message, NetPeer peer)
    {
        if (!TryResolveLeftRemainder(message.FromItemRosterData, out var leftRemainder, out var remainderError))
        {
            logger.Warning(
                "Rejected force supplies transfer with unverifiable left roster (Party={PartyId}, Request={RequestId}, Reason={Reason})",
                message.OwnerPartyId,
                message.ForceTransferId,
                remainderError);
        }
        else if (!villageHostileActionInterface.TryPeekForceTransfer(message.ForceTransferId, message.OwnerPartyId, out var pool))
        {
            logger.Warning(
                "Rejected force supplies transfer with stale or consumed pool (Party={PartyId}, Request={RequestId})",
                message.OwnerPartyId,
                message.ForceTransferId);
        }
        else if (!VillageHostileActionInterface.TryValidateSuppliesTakeAndRemainder(pool.SuppliesItems, message.BoughtItems, message.SoldItems, leftRemainder, out var error))
        {
            // The pool is deliberately left intact: a rejection must not mutate
            // pool state, so a false positive never destroys the reward.
            logger.Warning(
                "Rejected force supplies transfer exceeding the authorized pool (Party={PartyId}, Request={RequestId}, Reason={Reason})",
                message.OwnerPartyId,
                message.ForceTransferId,
                error);
        }
        else if (!villageHostileActionInterface.TryConsumeForceTransfer(message.ForceTransferId, message.OwnerPartyId, out _))
        {
            logger.Warning(
                "Rejected force supplies transfer with stale or consumed pool (Party={PartyId}, Request={RequestId})",
                message.OwnerPartyId,
                message.ForceTransferId);
        }
        else
        {
            logger.Information(
                "ForceTransfer supplies commit accepted (Party={PartyId}, Request={RequestId})",
                message.OwnerPartyId,
                message.ForceTransferId);
            return true;
        }

        if (peer != null)
            network.Send(peer, new SendInformationMessage("The village has nothing left to give."));
        return false;
    }

    internal bool TryResolveLeftRemainder(ItemRosterElement[] leftRosterData, out List<(string itemId, string modifierId, int amount)> remainder, out string error)
    {
        remainder = new List<(string itemId, string modifierId, int amount)>();
        error = null;
        if (leftRosterData == null)
            return true;

        for (var i = 0; i < leftRosterData.Length; i++)
        {
            var element = leftRosterData[i];
            var item = element.EquipmentElement.Item;
            if (item == null && element.Amount == 0)
            {
                // Vanilla leaves empty tombstone slots behind when a kind is fully
                // taken. They carry no outflow, so they are skipped, not rejected.
                // A null item with any other amount is corrupt and rejected below.
                continue;
            }
            if (!objectManager.TryGetId(item, out var itemId))
            {
                // Either a corrupt slot (null item, positive amount) or a real item
                // the server cannot resolve.
                error = $"left remainder element [{i}/{leftRosterData.Length}] without registry id " +
                    $"(Amount={element.Amount}, ItemNull={item == null}, StringId={item?.StringId ?? "<null>"})";
                return false;
            }

            string modifierId = null;
            var modifier = element.EquipmentElement.ItemModifier;
            if (modifier != null &&
                !objectManager.TryGetId(modifier, out modifierId))
            {
                error = $"left remainder element [{i}/{leftRosterData.Length}] modifier without registry id " +
                    $"(Amount={element.Amount}, StringId={modifier?.StringId ?? "<null>"})";
                return false;
            }

            remainder.Add((itemId, modifierId, element.Amount));
        }

        return true;
    }

    // Pairs each hero's traded equipment with the server's live equipment, which this trade has not been applied to yet
    private List<HeroTradeEquipment> GetHeroTradeEquipments(Dictionary<string, EquipmentData[]> characterIdEquipmentsData)
    {
        var heroEquipments = new List<HeroTradeEquipment>();
        if (characterIdEquipmentsData == null) return heroEquipments;

        foreach (var characterIdEquipment in characterIdEquipmentsData)
        {
            if (characterIdEquipment.Value == null) continue;
            if (!objectManager.TryGetObjectWithLogging<Hero>(characterIdEquipment.Key, out var hero)) continue;

            var tradedSets = new List<EquipmentElement[]>();
            var preTradeSets = new List<EquipmentElement[]>();
            foreach (var equipmentData in characterIdEquipment.Value)
            {
                var liveEquipment = GetLiveEquipment(hero.CharacterObject, equipmentData.EquipmentType);
                if (equipmentData.ItemSlots == null || liveEquipment == null) continue;

                tradedSets.Add(equipmentData.ItemSlots);
                preTradeSets.Add(liveEquipment._itemSlots);
            }

            heroEquipments.Add(new HeroTradeEquipment(tradedSets.ToArray(), preTradeSets.ToArray()));
        }

        return heroEquipments;
    }

    // Picks the hero's equipment set of the given type, the same sets UpdateEquipmentWithData writes
    private static Equipment GetLiveEquipment(CharacterObject character, Equipment.EquipmentType equipmentType)
    {
        if (equipmentType == Equipment.EquipmentType.Battle) return character.FirstBattleEquipment;
        if (equipmentType == Equipment.EquipmentType.Civilian) return character.FirstCivilianEquipment;
        if (equipmentType == Equipment.EquipmentType.Stealth) return character.FirstStealthEquipment;
        return null;
    }

    // Reads the merchant's current gold the same way the vanilla merchant and caravan inventory listeners do
    private static int GetLiveMerchantGold(SettlementComponent settlementComponent, MobileParty mobileParty, int fallback)
    {
        if (settlementComponent != null) return settlementComponent.Gold;
        if (mobileParty != null) return mobileParty.PartyTradeGold;
        return fallback;
    }

    private (ItemRosterElementData, int)[] ResolveTradeItemIds(
        IEnumerable<(ItemRosterElement, int)> items)
    {
        var resolvedItems = new List<(ItemRosterElementData, int)>();

        foreach (var (item, count) in items)
        {
            if (TryResolveItemRosterId(item, out var resolvedItem))
            {
                resolvedItems.Add((resolvedItem, count));
            }
        }

        return resolvedItems.ToArray();
    }

    internal (ItemRosterElementData, int)[] ResolveLeftLootIds(ItemRoster items)
    {
        var resolvedItems = new List<(ItemRosterElementData, int)>();

        for (int i = 0; i < items.Count; i++)
        {
            if (TryResolveItemRosterId(items[i], out var resolvedItem))
            {
                resolvedItems.Add((resolvedItem, items[i].Amount));
            }
        }

        return resolvedItems.ToArray();
    }

    private List<(ItemRosterElement, int)> ResolveTradeItems(
        IEnumerable<(ItemRosterElementData, int)> items)
    {
        var resolvedItems = new List<(ItemRosterElement, int)>();

        if (items == null)
            return resolvedItems;

        foreach (var (itemData, count) in items)
        {
            if (TryResolveItemRosterElement(itemData, out var item))
            {
                resolvedItems.Add((item, count));
            }
        }

        return resolvedItems;
    }

    private bool TryResolveItemRosterElement(ItemRosterElementData data, out ItemRosterElement result)
    {
        result = default;

        var itemObjectData = data.ItemObjectData;

        if (!objectManager.TryGetObject<ItemObject>(itemObjectData.ItemObjectId, out var itemObject))
        {
            logger.Error("Failed to get {type} with id: {id}", typeof(ItemObject), itemObjectData.ItemObjectId);
            return false;
        }

        ItemModifier itemModifier = null;
        if (!itemObjectData.ItemModifierNull && !objectManager.TryGetObject(itemObjectData.ItemModifierId, out itemModifier))
        {
            logger.Error("Failed to get {type} with id: {id}", typeof(ItemModifier), itemObjectData.ItemModifierId);
            return false;
        }

        using (new AllowedThread())
        {
            result = new ItemRosterElement(itemObject, data.Amount, itemModifier);
        }

        return true;
    }

    private bool TryResolveItemRosterId(ItemRosterElement itemRosterElement, out ItemRosterElementData result)
    {
        result = default;

        if (!objectManager.TryGetId(itemRosterElement.EquipmentElement.Item, out var itemObjectId))
        {
            logger.Error("Failed to get id for {type}", nameof(itemRosterElement.EquipmentElement.Item));
            return false;
        }

        string itemModifierId = null;
        if (itemRosterElement.EquipmentElement.ItemModifier is not null && !objectManager.TryGetId(itemRosterElement.EquipmentElement.ItemModifier, out itemModifierId))
        {
            logger.Error("Failed to get id for {type}", nameof(itemRosterElement.EquipmentElement.ItemModifier));
            return false;
        }

        var itemModifierNull = itemRosterElement.EquipmentElement.ItemModifier is null;

        result = new ItemRosterElementData(
            new ItemObjectData(itemObjectId, itemModifierId, itemModifierNull),
            itemRosterElement.Amount
        );

        return true;
    }

    private Dictionary<string, EquipmentData[]> ResolveCharacterIdEquipmentsData(MobileParty party, CharacterObject initialCharacter)
    {
        var characterIdEquipmentsData = new Dictionary<string, EquipmentData[]>();
        bool initialCharacterInParty = false;

        for (int i = 0; i < party.MemberRoster.Count; i++)
        {
            var character = party.MemberRoster.GetElementCopyAtIndex(i).Character;

            AddHeroEquipmentData(characterIdEquipmentsData, character);

            if (character == initialCharacter)
            {
                initialCharacterInParty = true;
            }
        }

        if (!initialCharacterInParty)
        {
            AddHeroEquipmentData(characterIdEquipmentsData, initialCharacter);
        }

        return characterIdEquipmentsData;
    }

    private void AddHeroEquipmentData(Dictionary<string, EquipmentData[]> characterIdEquipmentsData, CharacterObject character)
    {
        if (!character.IsHero) return;

        if (!objectManager.TryGetIdWithLogging(character.HeroObject, out var heroId)) return;

        characterIdEquipmentsData[heroId] = new EquipmentData[]
        {
            new EquipmentData(character.FirstBattleEquipment._equipmentType, character.FirstBattleEquipment._itemSlots),
            new EquipmentData(character.FirstCivilianEquipment._equipmentType, character.FirstCivilianEquipment._itemSlots),
            new EquipmentData(character.FirstStealthEquipment._equipmentType, character.FirstStealthEquipment._itemSlots)
        };
    }

    private void ResolveCharacterEquipmentsData(Dictionary<string, EquipmentData[]> characterIdEquipmentsData, out Dictionary<CharacterObject, Equipment[]> characterEquipmentsData)
    {
        characterEquipmentsData = new();
        foreach (KeyValuePair<string, EquipmentData[]> characterIdEquipment in characterIdEquipmentsData)
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(characterIdEquipment.Key, out var hero)) continue;

            var character = hero.CharacterObject;
            characterEquipmentsData[character] = new Equipment[3];
            for (int i = 0; i < 3; i++)
            {
                characterEquipmentsData[character][i] = ResolveEquipmentData(characterIdEquipment.Value[i]);
            }
        }
    }
    
    private Equipment ResolveEquipmentData(EquipmentData equipmentData)
    {
        Equipment equipment = new(equipmentData.EquipmentType);
        for (int i = 0; i < Equipment.EquipmentSlotLength; i++)
        {
            equipment._itemSlots[i] = equipmentData.ItemSlots[i];
        }
        return equipment;
    }
}
