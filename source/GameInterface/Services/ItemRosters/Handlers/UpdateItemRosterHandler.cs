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
using TaleWorlds.Core;

namespace GameInterface.Services.ItemRosters.Handlers;

/// <summary>
/// Handles UpdateItemRoster.
/// </summary>
internal class UpdateItemRosterHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<UpdateItemRosterHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPartyScreenRosterRefresher partyScreenRosterRefresher;
    private readonly IInventoryScreenRosterRefresher inventory;

    public UpdateItemRosterHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPartyScreenRosterRefresher partyScreenRosterRefresher,
        IInventoryScreenRosterRefresher inventory)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.partyScreenRosterRefresher = partyScreenRosterRefresher;
        this.inventory = inventory;

        messageBroker.Subscribe<UpdateItemRoster>(Handle);
    }

    public void Handle(MessagePayload<UpdateItemRoster> payload)
    {
        var msg = payload.What;

        // AddToCountsOverride already defers its apply to the game loop, but the id
        // resolution below ran on the receive thread, so it could miss an item or roster
        // whose create was deferred and has not drained yet. Resolving inside the game
        // loop keeps this lookup ordered behind that create. The override's own
        // GameThread.Run then runs inline because we are already on the game-loop thread.
        GameThread.Run(() =>
        {
            try
            {
                if (objectManager.TryGetObject(msg.ItemId, out ItemObject item) == false)
                {
                    Logger.Error("Unable to find item with id: {itemId}", msg.ItemId);
                    return;
                }

                ItemModifier modifier = null;
                if (msg.ItemModifierId != 0 && objectManager.TryGetObject(msg.ItemModifierId, out modifier) == false)
                {
                    Logger.Error("Failed to update item roster, ItemModifier '{itemModifierId}' not found", msg.ItemModifierId);
                    return;
                }

                if (!objectManager.TryGetObjectWithLogging<ItemRoster>(msg.ItemRosterId, out var itemRoster))
                {
                    return;
                }

                var element = new EquipmentElement(item, modifier);
                if (!inventory.TryApplyInventoryUpdate(itemRoster, element, msg.Amount) &&
                    !partyScreenRosterRefresher.TryApply(
                    itemRoster,
                    roster => ItemRosterPatch.AddToCountsOverride(roster, element, msg.Amount)))
                {
                    ItemRosterPatch.AddToCountsOverride(itemRoster, element, msg.Amount);
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(UpdateItemRoster));
            }
        });
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<UpdateItemRoster>(Handle);
    }
}
