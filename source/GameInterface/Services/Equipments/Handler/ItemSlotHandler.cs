using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Equipments.Interfaces;
using GameInterface.Services.Equipments.Messages;
using GameInterface.Services.Inventory.Interfaces;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using TaleWorlds.Core;


namespace GameInterface.Services.Equipments.Handlers
{
    /// <summary>
    /// Handles all changes to Equipments on client.
    /// </summary>
    public class ItemSlotHandler : IHandler
    {
        private readonly IMessageBroker messageBroker;
        private readonly IObjectManager objectManager;
        private readonly INetwork network;
        private readonly IEquipmentInterface equipmentInterface;
        private readonly IInventoryScreenRosterRefresher inventory;
        private readonly ILogger Logger = LogManager.GetLogger<ItemSlotHandler>();



        public ItemSlotHandler(
            IMessageBroker messageBroker,
            IObjectManager objectManager,
            INetwork network,
            IEquipmentInterface equipmentInterface,
            IInventoryScreenRosterRefresher inventory)
        {
            this.messageBroker = messageBroker;
            this.objectManager = objectManager;
            this.network = network;
            this.equipmentInterface = equipmentInterface;
            this.inventory = inventory;
            messageBroker.Subscribe<ItemSlotsArrayUpdated>(Handle);
            messageBroker.Subscribe<NetworkUpdateItemSlots>(Handle);
        }

        public void Dispose()
        {
            messageBroker.Unsubscribe<ItemSlotsArrayUpdated>(Handle);
            messageBroker.Unsubscribe<NetworkUpdateItemSlots>(Handle);
        }

        private void Handle(MessagePayload<ItemSlotsArrayUpdated> payload)
        {
            var data = payload.What;

            if (!TryGetId(data.Instance, out string EquipmentId)) return;
            if (!TryGetId(data.Value.Item, out string ItemId)) return;
            if (!TryGetId(data.Value.ItemModifier, out string ItemModifierId)) return;

            network.SendAll(new NetworkUpdateItemSlots(EquipmentId, ItemId, ItemModifierId, data.Index));
        }

        private void Handle(MessagePayload<NetworkUpdateItemSlots> payload)
        {
            var data = payload.What;

            // The struct array-element store mutates live campaign equipment state read by the
            // game loop / renderer; defer it to the main thread so it is ordered and atomic.
            // Resolve the ids inside the lambda so a deferred create can land before the lookup.
            GameThread.RunSafe(() =>
            {
                if (!objectManager.TryGetObjectWithLogging(
                        data.EquipmentId,
                        out Equipment equipment)) return;
                ItemObject item = null;
                if (data.ItemId != null &&
                    !objectManager.TryGetObjectWithLogging(
                        data.ItemId,
                        out item)) return;
                ItemModifier itemModifier = null;
                if (data.ItemModifierId != null &&
                    !objectManager.TryGetObjectWithLogging(
                        data.ItemModifierId,
                        out itemModifier)) return;

                // The server also sends unchanged slots, so only a stale copy gets written and redrawn
                var element = new EquipmentElement(item, itemModifier);
                if (equipment._itemSlots[data.Index].IsEqualTo(element)) return;

                // An open inventory screen also keeps the slot in its reset copy, otherwise Reset would undo it
                if (!inventory.TryApplyEquipmentUpdate(equipment, data.Index, element))
                {
                    equipment._itemSlots[data.Index] = element;
                }
                equipmentInterface.RefreshOwnerVisuals(equipment);
            }, context: nameof(NetworkUpdateItemSlots));
        }

        private bool TryGetId(object value, out string id)
        {
            id = null;
            if (value == null) return true;

            if (!objectManager.TryGetId(value, out id))
            {
                Logger.Error("Unable to get ID for instance of type {type}", value.GetType().Name);
                return false;
            }

            return true;
        }
    }
}

