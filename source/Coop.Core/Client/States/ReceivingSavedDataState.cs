using Common.Messaging;
using Coop.Core.Client.Messages;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.UI.Interfaces;
using System.Globalization;
using TaleWorlds.Localization;

namespace Coop.Core.Client.States;

/// <summary>
/// State Logic Controller for the Receiving Saved Data State
/// </summary>
public class ReceivingSavedDataState : ClientStateBase
{
    private readonly IMessageBroker messageBroker;
    private readonly ILoadingInterface loadingInterface;
    private readonly IGameStateInterface gameStateInterface;

    public ReceivingSavedDataState(
        IClientLogic logic,
        IMessageBroker messageBroker,
        ILoadingInterface loadingInterface,
        IGameStateInterface gameStateInterface) : base(logic)
    {
        this.messageBroker = messageBroker;
        this.loadingInterface = loadingInterface;
        this.gameStateInterface = gameStateInterface;
        messageBroker.Subscribe<NetworkGameSaveDataReceived>(Handle_NetworkGameSaveDataReceived);
        messageBroker.Subscribe<NetworkGameSaveDataProgress>(Handle_NetworkGameSaveDataProgress);

        loadingInterface.ShowLoadingScreen(
            new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign").ToString(),
            new TextObject("{=str_coop_connection_waiting_for_save_data}Waiting for host save data...").ToString());
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<NetworkGameSaveDataReceived>(Handle_NetworkGameSaveDataReceived);
        messageBroker.Unsubscribe<NetworkGameSaveDataProgress>(Handle_NetworkGameSaveDataProgress);
    }

    internal void Handle_NetworkGameSaveDataProgress(MessagePayload<NetworkGameSaveDataProgress> obj)
    {
        int remaining = obj.What.PacketsRemaining;
        string description = remaining > 0
            ? new TextObject("{=str_coop_connection_waiting_for_save_data_remaining}Waiting for host save data... {COUNT} save packets remaining")
                .SetTextVariable("COUNT", remaining.ToString("N0", CultureInfo.InvariantCulture))
                .ToString()
            : new TextObject("{=str_coop_connection_save_data_received}Host save data received.").ToString();

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign").ToString(),
            description);
    }

    internal void Handle_NetworkGameSaveDataReceived(MessagePayload<NetworkGameSaveDataReceived> obj)
    {
        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign").ToString(),
            new TextObject("{=str_coop_connection_preparing_save_data}Preparing host save data...").ToString());

        gameStateInterface.GoToMainMenu();

        var saveData = obj.What.GameSaveData;

        if (saveData == null) return;
        if (saveData.Length == 0) return;

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_loading_save_data}Loading host save data...").ToString());

        gameStateInterface.LoadSaveData(saveData);

        Logic.LoadSavedData();
    }

    public override void EnterMainMenu()
    {
        gameStateInterface.GoToMainMenu();
    }

    public override void Connect()
    {
    }

    public override void Disconnect()
    {
        gameStateInterface.GoToMainMenu();

        Logic.SetState<MainMenuState>();
    }

    public override void ExitGame()
    {
    }

    public override void LoadSavedData()
    {
        Logic.SetState<LoadingState>();
    }

    public override void StartCharacterCreation()
    {
    }

    public override void EnterCampaignState()
    {
    }

    public override void EnterMissionState()
    {
    }

    public override void ValidateModules()
    {
    }
}
