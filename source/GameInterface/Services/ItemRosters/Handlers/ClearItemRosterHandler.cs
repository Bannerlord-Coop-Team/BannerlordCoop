using Common;
using GameInterface.Services.Inventory.Interfaces;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.ItemRosters.Messages;
using GameInterface.Services.ItemRosters.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party;
using Serilog;
using System;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.ItemRosters.Handlers
{
    /// <summary>
    /// Handles ClearItemRoster.
    /// </summary>
    internal class ClearItemRosterHandler : IHandler
    {
        private static readonly ILogger Logger = LogManager.GetLogger<ClearItemRosterHandler>();
        private readonly IMessageBroker messageBroker;
        private readonly IObjectManager objectManager;
        private readonly IPartyScreenRosterRefresher partyScreenRosterRefresher;
        private readonly IInventoryScreenRosterRefresher inventory;

        public ClearItemRosterHandler(
            IMessageBroker messageBroker,
            IObjectManager objectManager,
            IPartyScreenRosterRefresher partyScreenRosterRefresher,
            IInventoryScreenRosterRefresher inventory) {
            this.messageBroker = messageBroker;
            this.objectManager = objectManager;
            this.partyScreenRosterRefresher = partyScreenRosterRefresher;
            this.inventory = inventory;

            messageBroker.Subscribe<ClearItemRoster>(Handle);
        }

        public void Handle(MessagePayload<ClearItemRoster> payload)
        {
            var data = payload.What;

            GameThread.Run(() =>
            {
                try
                {
                    if (!objectManager.TryGetObjectWithLogging<ItemRoster>(data.ItemRosterId, out var itemRoster)) return;

                    if (!inventory.TryClearInventory(itemRoster) &&
                        !partyScreenRosterRefresher.TryApply(itemRoster, ItemRosterPatch.ClearOverride))
                    {
                        ItemRosterPatch.ClearOverride(itemRoster);
                    }
                }
                catch (Exception e)
                {
                    Logger.Error(e, "Failed to apply ClearItemRoster");
                }
            });
        }

        public void Dispose()
        {
            messageBroker.Unsubscribe<ClearItemRoster>(Handle);
        }
    }
}
