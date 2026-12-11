using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Registry;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Clans;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties;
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
    private readonly IMapEventLoadCleaner mapEventLoadCleaner;
    private readonly ILeaderlessClanResolver leaderlessClanResolver;
    private readonly IEmptyLordPartyResetter emptyLordPartyResetter;
    private readonly IBattleRewardLoadRepairer battleRewardLoadRepairer;
    private readonly IModuleValidator moduleValidator;
    private readonly IGameStateInterface gameStateInterface;
    private readonly ILoadingInterface loadingInterface;
    private readonly IModuleInfoProvider moduleInfoProvider;

    public InitialServerState(
        IServerLogic context,
        IMessageBroker messageBroker,
        IRegistryManager registryManager,
        IMapEventLoadCleaner mapEventLoadCleaner,
        ILeaderlessClanResolver leaderlessClanResolver,
        IEmptyLordPartyResetter emptyLordPartyResetter,
        IBattleRewardLoadRepairer battleRewardLoadRepairer,
        IModuleInfoProvider moduleInfoProvider,
        IModuleValidator moduleValidator,
        IGameStateInterface gameStateInterface,
        ILoadingInterface loadingInterface) :
        base(context)
    {
        this.messageBroker = messageBroker;
        this.registryManager = registryManager;
        this.mapEventLoadCleaner = mapEventLoadCleaner;
        this.leaderlessClanResolver = leaderlessClanResolver;
        this.emptyLordPartyResetter = emptyLordPartyResetter;
        this.battleRewardLoadRepairer = battleRewardLoadRepairer;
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
            new TextObject("{=str_coop_connection_hosting_title}Hosting Coop Server").ToString(),
            new TextObject("{=str_coop_connection_registering_campaign_objects}Registering campaign objects...").ToString());

        // Register all objects after main party is removed to keep order
        registryManager.RegisterAllGameObjects();

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_hosting_title}Hosting Coop Server").ToString(),
            new TextObject("{=str_coop_connection_applying_object_lifetimes}Applying synced object lifetimes...").ToString());
        registryManager.PatchLifetimes();
        mapEventLoadCleaner.CleanUpLoadedMapEvents();
        leaderlessClanResolver.RepairLoadedClans();
        emptyLordPartyResetter.ResetEmptyLordParties();
        battleRewardLoadRepairer.RepairLoadedRewards();

        Logic.SetState<ServerRunningState>();
    }

    public override void Start()
    {
#if DEBUG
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
