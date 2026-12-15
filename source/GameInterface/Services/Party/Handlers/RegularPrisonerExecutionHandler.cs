using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.Players;
using Serilog;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Party.Handlers;

/// <summary>
/// Sends a regular prisoner execution from the party screen to the server, which removes the prisoner
/// from the sender's party. The open party screen updates from the replicated roster change.
/// </summary>
internal class RegularPrisonerExecutionHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<RegularPrisonerExecutionHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IRegularPrisonerExecutor executor;
    private readonly ISendCoalescer sendCoalescer;

    public RegularPrisonerExecutionHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        IRegularPrisonerExecutor executor,
        ISendCoalescer sendCoalescer = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.executor = executor;
        this.sendCoalescer = sendCoalescer;

        messageBroker.Subscribe<RegularPrisonerExecutionAttempted>(Handle_RegularPrisonerExecutionAttempted);
        messageBroker.Subscribe<NetworkExecuteRegularPrisoner>(Handle_NetworkExecuteRegularPrisoner);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RegularPrisonerExecutionAttempted>(Handle_RegularPrisonerExecutionAttempted);
        messageBroker.Unsubscribe<NetworkExecuteRegularPrisoner>(Handle_NetworkExecuteRegularPrisoner);
    }

    // Client
    private void Handle_RegularPrisonerExecutionAttempted(MessagePayload<RegularPrisonerExecutionAttempted> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.Character, out var characterId)) return;

        network.SendAll(new NetworkExecuteRegularPrisoner(characterId));
    }

    // Server
    private void Handle_NetworkExecuteRegularPrisoner(MessagePayload<NetworkExecuteRegularPrisoner> obj)
    {
        var sender = obj.Who;
        var characterId = obj.What.CharacterId;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetSenderHero(sender, out var hero))
            {
                Logger.Warning("Ignoring execution of prisoner {CharacterId} from a peer without a hero", characterId);
                return;
            }

            if (!objectManager.TryGetObjectWithLogging<CharacterObject>(characterId, out var character)) return;

            var prisonRoster = hero.PartyBelongedTo?.PrisonRoster;
            if (!executor.TryExecuteOne(prisonRoster, character))
            {
                // The prisoner escaped, was sold or was already executed since the player clicked.
                Logger.Information("Ignoring execution of prisoner {CharacterId} that is no longer held by {HeroId}", characterId, hero.StringId);
                return;
            }

            if (objectManager.TryGetHandle(prisonRoster, out var rosterId))
                sendCoalescer?.FlushInstance(rosterId, network);
        });
    }
}
