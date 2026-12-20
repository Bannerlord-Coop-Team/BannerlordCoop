using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Coop.Core.Server.Services.Kingdoms;
using Coop.Core.Server.Services.MobileParties;
using Coop.Core.Server.Services.Save;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System;

namespace Coop.Core.Server.Connections;

/// <summary>
/// Aggregates the services shared across the connection states so each state can be created with
/// <c>new</c> instead of being resolved from the DI container. Registered once and threaded through
/// the connection state machine by <see cref="ConnectionLogic"/>.
/// </summary>
public class ConnectionContext
{
    public ConnectionContext(
        IMessageBroker messageBroker,
        INetwork network,
        IModuleValidator moduleValidator,
        IModuleInfoProvider moduleInfoProvider,
        IModuleNameProvider moduleNameProvider,
        IPlayerManager playerManager,
        IPlayerPartyRestorer playerPartyRestorer,
        IPlayerCreationRollback playerCreationRollback,
        IObjectManager objectManager,
        IHeroInterface heroInterface,
        Func<IJoinSaveTransfer> createJoinSaveTransfer,
        IConnectionMessageQueue connectionMessageQueue,
        ISendCoalescer coalescer,
        IExistingPlayerSender existingPlayerSender,
        IPlayerAccessControl playerAccessControl,
        IJoinCampaignBaselineSender joinCampaignBaselineSender,
        IJoinCampaignKingdomBaseLineSender joinCampaignKingdomBaseLineSender,
        IJoinValidationDenialLog joinValidationDenialLog,
        IAdvancedStartInterface advancedStartInterface)
    {
        MessageBroker = messageBroker;
        Network = network;
        ModuleValidator = moduleValidator;
        ModuleInfoProvider = moduleInfoProvider;
        ModuleNameProvider = moduleNameProvider;
        PlayerManager = playerManager;
        PlayerPartyRestorer = playerPartyRestorer;
        PlayerCreationRollback = playerCreationRollback;
        ObjectManager = objectManager;
        HeroInterface = heroInterface;
        CreateJoinSaveTransfer = createJoinSaveTransfer;
        ConnectionMessageQueue = connectionMessageQueue;
        Coalescer = coalescer;
        ExistingPlayerSender = existingPlayerSender;
        PlayerAccessControl = playerAccessControl;
        JoinCampaignBaselineSender = joinCampaignBaselineSender;
        JoinCampaignKingdomBaseLineSender = joinCampaignKingdomBaseLineSender;
        JoinValidationDenialLog = joinValidationDenialLog;
        AdvancedStartInterface = advancedStartInterface;
    }

    public IMessageBroker MessageBroker { get; }
    public INetwork Network { get; }
    public IModuleValidator ModuleValidator { get; }
    public IModuleInfoProvider ModuleInfoProvider { get; }
    public IModuleNameProvider ModuleNameProvider { get; }
    public IPlayerManager PlayerManager { get; }
    public IPlayerPartyRestorer PlayerPartyRestorer { get; }
    public IPlayerCreationRollback PlayerCreationRollback { get; }
    public IObjectManager ObjectManager { get; }
    public IHeroInterface HeroInterface { get; }

    // SaveGameHandler pairs start and end by sender, so each transfer needs its own instance.
    public Func<IJoinSaveTransfer> CreateJoinSaveTransfer { get; }

    public IConnectionMessageQueue ConnectionMessageQueue { get; }
    public ISendCoalescer Coalescer { get; }
    public IExistingPlayerSender ExistingPlayerSender { get; }
    public IPlayerAccessControl PlayerAccessControl { get; }
    public IJoinCampaignBaselineSender JoinCampaignBaselineSender { get; }
    public IJoinCampaignKingdomBaseLineSender JoinCampaignKingdomBaseLineSender { get; }
    public IJoinValidationDenialLog JoinValidationDenialLog { get; }
    public IAdvancedStartInterface AdvancedStartInterface { get; }
}
