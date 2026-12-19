using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Coop.Core.Common;
using Coop.Core.Common.Session;
using Coop.Core.Server.Services.Save;
using GameInterface.Registry;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.UI.Interfaces;
using Serilog;
using TaleWorlds.Localization;

namespace Coop.Core.Server.States;

/// <summary>
/// State represting the server has just started
/// </summary>
public class InitialServerState : ServerStateBase
{
    private static readonly ILogger Logger = LogManager.GetLogger<InitialServerState>();

    private readonly IMessageBroker messageBroker;
    private readonly IRegistryManager registryManager;
    private readonly ILoadedSaveRepairer loadedSaveRepairer;
    private readonly IModuleValidator moduleValidator;
    private readonly IGameStateInterface gameStateInterface;
    private readonly ILoadingInterface loadingInterface;
    private readonly IModuleInfoProvider moduleInfoProvider;

    public InitialServerState(
        IServerLogic context,
        IMessageBroker messageBroker,
        IRegistryManager registryManager,
        ILoadedSaveRepairer loadedSaveRepairer,
        IModuleInfoProvider moduleInfoProvider,
        IModuleValidator moduleValidator,
        IGameStateInterface gameStateInterface,
        ILoadingInterface loadingInterface) :
        base(context)
    {
        this.messageBroker = messageBroker;
        this.registryManager = registryManager;
        this.loadedSaveRepairer = loadedSaveRepairer;
        this.moduleValidator = moduleValidator;
        this.gameStateInterface = gameStateInterface;
        this.loadingInterface = loadingInterface;
        this.moduleInfoProvider = moduleInfoProvider;
        messageBroker.Subscribe<CampaignReady>(Handle_CampaignReady);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<CampaignReady>(Handle_CampaignReady);
    }

    internal void Handle_CampaignReady(MessagePayload<CampaignReady> payload)
    {
        // Warn the host if an unsupported DLC is enabled before the server becomes joinable; clients with one
        // enabled are rejected separately during module validation.
        if (!moduleValidator.ValidateNoDlc(moduleInfoProvider.GetModuleInfos(), out var dlcError))
        {
            Logger.Error("Hosting with unsupported modules enabled. {error}", dlcError);
        }

        // Remove server party
        messageBroker.Publish(this, new RemoveMainParty());

        loadingInterface.SetLoadingMessage(
            ConnectionTexts.HostingTitle,
            ConnectionTexts.RegisteringCampaignObjects);

        // Register all objects after main party is removed to keep order
        registryManager.RegisterAllGameObjects();

        loadingInterface.SetLoadingMessage(
            ConnectionTexts.HostingTitle,
            ConnectionTexts.ApplyingObjectLifetimes);
        registryManager.PatchLifetimes();
        loadedSaveRepairer.RepairLoadedSave();

        Logic.SetState<ServerRunningState>();
    }

    public override void Start()
    {
#if DEBUG
        // StartServerLogic loads the explicit /coopsave after this state starts, even without an owner process.
        if (ManagedServerConfig.HasAutoLoadSave) return;

        loadingInterface.ShowLoadingScreen();
        // The MP dev save predates NavalDLC, so a NavalDLC server loads MP_Naval instead, or starts a new campaign on a machine
        // that has no MP_Naval save.
        if (ModInformation.IsNavalEnabled)
            gameStateInterface.LoadGameOrStartNew("MP_Naval");
        else
            gameStateInterface.LoadGame("MP");
#endif
    }

    public override void Stop()
    {
    }
}
