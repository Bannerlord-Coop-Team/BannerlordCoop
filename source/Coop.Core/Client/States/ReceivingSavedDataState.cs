using Coop.Api.Messaging;
using Coop.Core.Client.Messages;
using Coop.Core.Common;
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
            ConnectionTexts.JoiningCampaignTitle,
            new TextObject("{=str_coop_connection_waiting_for_save_data}Waiting for host save data..."));
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<NetworkGameSaveDataReceived>(Handle_NetworkGameSaveDataReceived);
        messageBroker.Unsubscribe<NetworkGameSaveDataProgress>(Handle_NetworkGameSaveDataProgress);
    }

    internal void Handle_NetworkGameSaveDataProgress(MessagePayload<NetworkGameSaveDataProgress> obj)
    {
        int remaining = obj.What.PacketsRemaining;
        if (remaining <= 0)
        {
            loadingInterface.SetLoadingMessage(
                ConnectionTexts.JoiningCampaignTitle,
                new TextObject("{=str_coop_connection_save_data_received}Host save data received."));
            return;
        }

        TextObject description = new TextObject("{=str_coop_connection_waiting_for_save_data_remaining}" +
                "Waiting for host save data... {COUNT} save packets remaining")
            .SetTextVariable("COUNT", remaining.ToString("N0", CultureInfo.InvariantCulture));

        loadingInterface.SetLoadingMessage(
            ConnectionTexts.JoiningCampaignTitle,
            description);
    }

    internal void Handle_NetworkGameSaveDataReceived(MessagePayload<NetworkGameSaveDataReceived> obj)
    {
        loadingInterface.SetLoadingMessage(
            ConnectionTexts.JoiningCampaignTitle,
            new TextObject("{=str_coop_connection_preparing_save_data}Preparing host save data..."));

        gameStateInterface.GoToMainMenu();

        var saveData = obj.What.GameSaveData;

        if (saveData == null) return;
        if (saveData.Length == 0) return;

        loadingInterface.SetLoadingMessage(
            ConnectionTexts.LoadingHostCampaignTitle,
            new TextObject("{=str_coop_connection_loading_save_data}Loading host save data..."));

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
