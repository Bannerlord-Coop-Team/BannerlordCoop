using Coop.Api.Messaging;
using Coop.Core.Client.Messages;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.Services.Alleys.Messages;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.Caravans.Messages;
using GameInterface.Services.Companions.Messages;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Inventory.Messages;
using GameInterface.Services.Inventory.TradeSkills.Messages;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.NavalDLC.Messages;
using GameInterface.Services.ObjectManager.Messages;
using GameInterface.Services.OrderOfBattle.Messages;
using GameInterface.Services.Smithing.Messages;
using GameInterface.Services.Save.Interfaces;
using GameInterface.Services.Ships.Messages;
using GameInterface.Services.ViewData.Messages;
using GameInterface.Services.Workshops.Messages;

namespace Coop.Core.Client.Services.Save.Handler;

/// <summary>
/// Handles save data
/// </summary>
internal class SaveDataHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly ISaveNotificationInterface saveNotificationInterface;
    private NetworkGameSaveDataReceived saveDataMessage;

    public SaveDataHandler(
        IMessageBroker messageBroker,
        ISaveNotificationInterface saveNotificationInterface)
    {
        this.messageBroker = messageBroker;
        this.saveNotificationInterface = saveNotificationInterface;

        messageBroker.Subscribe<NetworkGameSaveDataReceived>(Handle_NetworkGameSaveDataReceived);
        messageBroker.Subscribe<NetworkGameSaveStateChanged>(Handle_NetworkGameSaveStateChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkGameSaveDataReceived>(Handle_NetworkGameSaveDataReceived);
        messageBroker.Unsubscribe<NetworkGameSaveStateChanged>(Handle_NetworkGameSaveStateChanged);
        saveNotificationInterface.SetSaving(false);
    }

    private void Handle_NetworkGameSaveStateChanged(MessagePayload<NetworkGameSaveStateChanged> payload)
    {
        saveNotificationInterface.SetSaving(payload.What.IsSaving);
    }

    private void Handle_NetworkGameSaveDataReceived(MessagePayload<NetworkGameSaveDataReceived> obj)
    {
        // The loading screen is intentionally NOT ended here: save data has only just
        // arrived and the server world has not loaded yet. It is ended once the campaign
        // is ready (see LoadingState.Handle_CampaignLoaded).
        saveDataMessage = obj.What;

        // Send options on server not part of the save game to clients
        messageBroker.Publish(this, new InitializeServerOptionsOnClient(saveDataMessage.ServerOptions));

        messageBroker.Publish(this, new InitializeClientCraftingData(saveDataMessage.CraftingPlayerData));
        messageBroker.Publish(this, new InitializeClientWorkshopData(saveDataMessage.WorkshopPlayerData));
        messageBroker.Publish(this, new InitializeClientCaravansData(saveDataMessage.CaravansPlayerData));
        messageBroker.Publish(this, new InitializeClientAlleyData(saveDataMessage.AlleyPlayerData));
        messageBroker.Publish(this, new InitializeClientInteractionsData(saveDataMessage.InteractionsPlayerData));
        messageBroker.Publish(this, new InitializeClientTradeData(saveDataMessage.TradePlayerData));
        messageBroker.Publish(this, new InitializeClientInventoryData(saveDataMessage.InventoryPlayerData));
        messageBroker.Publish(this, new InitializeClientHeroMeetingData(saveDataMessage.HeroMeetingData));
        messageBroker.Publish(this, new InitializeClientAgingData(saveDataMessage.AgingPlayerData));
        messageBroker.Publish(this, new InitializeClientClanFinance(saveDataMessage.ClanFinance));
        messageBroker.Publish(this, new InitializeClientNavalData(saveDataMessage.NavalPlayerData));
        messageBroker.Publish(this, new InitializeClientMooredShips(saveDataMessage.NavalPlayerData));
        messageBroker.Publish(this, new InitializeClientOrderOfBattleData(saveDataMessage.OrderOfBattlePlayerData));
        messageBroker.Publish(this, new InitializeClientViewData(saveDataMessage.ViewDataPlayerData));
        messageBroker.Publish(this, new InitializeClientBloodFeudData(saveDataMessage.BloodFeudPlayerData));
        messageBroker.Publish(this, new InitializeClientCompanionData(saveDataMessage.CompanionPlayerData));
        messageBroker.Publish(this, new InitializeClientAttachmentIdMap(saveDataMessage.AttachmentIdMap));
        messageBroker.Publish(this, new InitializeClientHeldLootShips(saveDataMessage.HeldLootShipIds));
        // Add any other CoopSession data initialisations for clients here
    }
}
