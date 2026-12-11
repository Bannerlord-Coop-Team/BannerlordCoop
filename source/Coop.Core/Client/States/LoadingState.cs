using Common.Messaging;
using GameInterface.Registry;
using GameInterface.Services.Entity;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.UI.Interfaces;
using TaleWorlds.Localization;

namespace Coop.Core.Client.States;

/// <summary>
/// State Logic Controller for the Loading Client State
/// </summary>
public class LoadingState : ClientStateBase
{
    private readonly IMessageBroker messageBroker;
    private readonly IRegistryManager registryManager;
    private readonly IHeroInterface heroInterface;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IPlayerManager playerRegistry;
    private readonly IGameStateInterface gameStateInterface;
    private readonly ILoadingInterface loadingInterface;

    public LoadingState(
        IClientLogic logic,
        IMessageBroker messageBroker,
        IRegistryManager registryManager,
        IHeroInterface heroInterface,
        IControllerIdProvider controllerIdProvider,
        IPlayerManager playerRegistry,
        IGameStateInterface gameStateInterface,
        ILoadingInterface loadingInterface) : base(logic)
    {
        this.messageBroker = messageBroker;
        this.registryManager = registryManager;
        this.heroInterface = heroInterface;
        this.controllerIdProvider = controllerIdProvider;
        this.playerRegistry = playerRegistry;
        this.gameStateInterface = gameStateInterface;
        this.loadingInterface = loadingInterface;

        messageBroker.Subscribe<CampaignReady>(Handle_CampaignLoaded);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<CampaignReady>(Handle_CampaignLoaded);
    }

    public override void EnterMainMenu()
    {
        gameStateInterface.GoToMainMenu();
    }

    internal void Handle_CampaignLoaded(MessagePayload<CampaignReady> obj)
    {
        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_registering_campaign_objects}Registering campaign objects...").ToString());
        registryManager.RegisterAllGameObjects();

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_applying_object_lifetimes}Applying synced object lifetimes...").ToString());
        registryManager.PatchLifetimes();

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_registering_player_control}Registering player control...").ToString());
        RegisterPlayerAsControlled();

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_switching_to_hero}Switching to your hero...").ToString());
        heroInterface.SwitchToPlayer(Logic.Player);

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_entering_campaign}Entering campaign...").ToString());
        Logic.EnterCampaignState();
    }

    public override void Connect()
    {
    }

    public override void Disconnect()
    {
        gameStateInterface.GoToMainMenu();
    }

    public override void ExitGame()
    {
    }

    public override void LoadSavedData()
    {
    }

    public override void StartCharacterCreation()
    {
    }

    public override void EnterCampaignState()
    {
        Logic.SetState<CampaignState>();
    }

    public override void EnterMissionState()
    {
    }

    public override void ValidateModules()
    {
    }

    /// <summary>
    /// Registers the client's own hero and party as controlled by this client so that
    /// the client owns its party's movement/AI once it switches to it. Mirrors the
    /// server registering all parties as controlled when its save loads.
    /// </summary>
    private void RegisterPlayerAsControlled()
    {
        var player = Logic.Player;

        playerRegistry.AddPlayer(player);
    }
}
