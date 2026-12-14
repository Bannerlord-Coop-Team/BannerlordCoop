using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Registry;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.Clans;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.UI.Interfaces;

namespace Coop.Core.Server.States;

/// <summary>
/// Aggregates the services shared across the server states so each state can be created with
/// <c>new</c> instead of being resolved from the DI container. Threaded through the server state
/// machine by <see cref="ServerLogic"/>.
/// </summary>
public class ServerContext
{
    public ServerContext(
        IMessageBroker messageBroker,
        INetwork network,
        IRegistryManager registryManager,
        IMapEventLoadCleaner mapEventLoadCleaner,
        ILeaderlessClanResolver leaderlessClanResolver,
        IEmptyLordPartyResetter emptyLordPartyResetter,
        IBattleRewardLoadRepairer battleRewardLoadRepairer,
        IModuleValidator moduleValidator,
        IModuleInfoProvider moduleInfoProvider,
        IGameStateInterface gameStateInterface,
        ILoadingInterface loadingInterface)
    {
        MessageBroker = messageBroker;
        Network = network;
        RegistryManager = registryManager;
        MapEventLoadCleaner = mapEventLoadCleaner;
        LeaderlessClanResolver = leaderlessClanResolver;
        EmptyLordPartyResetter = emptyLordPartyResetter;
        BattleRewardLoadRepairer = battleRewardLoadRepairer;
        ModuleValidator = moduleValidator;
        ModuleInfoProvider = moduleInfoProvider;
        GameStateInterface = gameStateInterface;
        LoadingInterface = loadingInterface;
    }

    public IMessageBroker MessageBroker { get; }
    public INetwork Network { get; }
    public IRegistryManager RegistryManager { get; }
    public IMapEventLoadCleaner MapEventLoadCleaner { get; }
    public ILeaderlessClanResolver LeaderlessClanResolver { get; }
    public IEmptyLordPartyResetter EmptyLordPartyResetter { get; }
    public IBattleRewardLoadRepairer BattleRewardLoadRepairer { get; }
    public IModuleValidator ModuleValidator { get; }
    public IModuleInfoProvider ModuleInfoProvider { get; }
    public IGameStateInterface GameStateInterface { get; }
    public ILoadingInterface LoadingInterface { get; }
}
