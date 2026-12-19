using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Messages;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Settlements.Handlers;

internal class SettlementSneakInHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<SettlementSneakInHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly ISessionInteractionsPlayerDataInterface sessionInteractionsPlayerDataInterface;
    private readonly IPlayerManager playerManager;

    public SettlementSneakInHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        ISessionInteractionsPlayerDataInterface sessionInteractionsPlayerDataInterface,
        IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.sessionInteractionsPlayerDataInterface = sessionInteractionsPlayerDataInterface;
        this.playerManager = playerManager;

        messageBroker.Subscribe<AddSettlementAsSneakedIn>(Handle_AddSettlementAsSneakedIn);
        messageBroker.Subscribe<NetworkAddSettlementAsSneakedIn>(Handle_NetworkAddSettlementAsSneakedIn);

        messageBroker.Subscribe<TakenPrisonerDuringSneakIn>(Handle_TakenPrisonerDuringSneakIn);
        messageBroker.Subscribe<NetworkTakenPrisonerDuringSneakIn>(Handle_NetworkTakenPrisonerDuringSneakIn);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<AddSettlementAsSneakedIn>(Handle_AddSettlementAsSneakedIn);
        messageBroker.Unsubscribe<NetworkAddSettlementAsSneakedIn>(Handle_NetworkAddSettlementAsSneakedIn);

        messageBroker.Unsubscribe<TakenPrisonerDuringSneakIn>(Handle_TakenPrisonerDuringSneakIn);
        messageBroker.Unsubscribe<NetworkTakenPrisonerDuringSneakIn>(Handle_NetworkTakenPrisonerDuringSneakIn);
    }

    private void Handle_AddSettlementAsSneakedIn(MessagePayload<AddSettlementAsSneakedIn> obj)
    {
        var data = obj.What;

        if (!objectManager.TryGetIdWithLogging(data.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(data.CurrentSettlement, out var currentSettlementId)) return;

        var message = new NetworkAddSettlementAsSneakedIn(mainHeroId, currentSettlementId);
        network.SendAll(message);
    }

    private void Handle_NetworkAddSettlementAsSneakedIn(MessagePayload<NetworkAddSettlementAsSneakedIn> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            // Validate hero and settlement ids before adding to CoopSession
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var _)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(data.CurrentSettlementId, out var _)) return;

            sessionInteractionsPlayerDataInterface.AddSettlementSneakedIn(data.MainHeroId, data.CurrentSettlementId);
        });
    }

    private void Handle_TakenPrisonerDuringSneakIn(MessagePayload<TakenPrisonerDuringSneakIn> obj)
    {
        var data = obj.What;

        if (!objectManager.TryGetIdWithLogging(data.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(data.CurrentSettlement, out var currentSettlementId)) return;

        var message = new NetworkTakenPrisonerDuringSneakIn(mainHeroId, currentSettlementId);
        network.SendAll(message);
    }

    private void Handle_NetworkTakenPrisonerDuringSneakIn(MessagePayload<NetworkTakenPrisonerDuringSneakIn> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(data.CurrentSettlementId, out var currentSettlement)) return;

            mainHero.PartyBelongedTo?.Party.AddElementToMemberRoster(mainHero.CharacterObject, -1, true);
            TakePrisonerAction.Apply(currentSettlement.Party, mainHero);
        });
    }
}
