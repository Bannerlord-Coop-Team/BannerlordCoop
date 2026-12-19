using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Common.Services.Connection.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.UI.Interfaces;
using TaleWorlds.Localization;

namespace Coop.Core.Server.States;

/// <summary>
/// State representing the server is in the campaign and running
/// </summary>
public class ServerRunningState : ServerStateBase
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IGameStateInterface gameStateInterface;

    public ServerRunningState(
        IServerLogic logic,
        IMessageBroker messageBroker,
        INetwork network,
        IGameStateInterface gameStateInterface,
        ILoadingInterface loadingInterface) : base(logic)    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.gameStateInterface = gameStateInterface;

        // Start server
        network.Start();

        loadingInterface.HideLoadingScreen();

        messageBroker.Subscribe<MainMenuEntered>(Handle_MainMenuEntered);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<MainMenuEntered>(Handle_MainMenuEntered);
    }

    public override void Start()
    {
    }

    public override void Stop()
    {
        // Stop server
        network.Dispose();

        // Go to main menu
        gameStateInterface.GoToMainMenu();
    }

    internal void Handle_MainMenuEntered(MessagePayload<MainMenuEntered> payload)
    {
        var serverStopped = new TextObject("{=str_coop_server_stopped}Server has been stopped");
        messageBroker.Publish(this, new SendPopupMessage(serverStopped));
        messageBroker.Publish(this, new EndCoopMode());

        Logic.SetState<InitialServerState>();
    }
}
