using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Caravans.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Helpers;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Caravans.Handlers;

internal class FormPlayerClanCaravanHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<FormPlayerClanCaravanHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;

    public FormPlayerClanCaravanHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;

        messageBroker.Subscribe<FormPlayerClanCaravan>(Handle_FormPlayerClanCaravan);
        messageBroker.Subscribe<NetworkFormPlayerClanCaravan>(Handle_NetworkFormPlayerClanCaravan);
        messageBroker.Subscribe<NetworkFadeOutNewCaravanLeader>(Handle_NetworkFadeOutNewCaravanLeader);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<FormPlayerClanCaravan>(Handle_FormPlayerClanCaravan);
        messageBroker.Unsubscribe<NetworkFormPlayerClanCaravan>(Handle_NetworkFormPlayerClanCaravan);
        messageBroker.Unsubscribe<NetworkFadeOutNewCaravanLeader>(Handle_NetworkFadeOutNewCaravanLeader);
    }

    private void Handle_FormPlayerClanCaravan(MessagePayload<FormPlayerClanCaravan> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.CaravanLeader, out var caravanLeaderId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.CurrentSettlement, out var currentSettlementId)) return;

        var message = new NetworkFormPlayerClanCaravan(mainHeroId, caravanLeaderId, currentSettlementId, obj.What.IsElite, obj.What.ShouldCreateConvoy, obj.What.GoldCost);
        network.SendAll(message);
    }

    private void Handle_NetworkFormPlayerClanCaravan(MessagePayload<NetworkFormPlayerClanCaravan> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, obj.What.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.MainHeroId, out var mainHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.CaravanLeaderId, out var caravanLeader)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.What.CurrentSettlementId, out var currentSettlement)) return;

            if (caravanLeader.CurrentSettlement != null)
            {
                LeaveSettlementAction.ApplyForCharacterOnly(caravanLeader);
            }
            PartyTemplateObject randomCaravanTemplate = CaravanHelper.GetRandomCaravanTemplate(currentSettlement.Culture, obj.What.IsElite, !obj.What.ShouldCreateConvoy);
            CaravanPartyComponent.CreateCaravanParty(mainHero, currentSettlement, randomCaravanTemplate, false, caravanLeader, null, obj.What.IsElite);
            GiveGoldAction.ApplyForCharacterToSettlement(mainHero, currentSettlement, obj.What.GoldCost, false);

            // Send message to all clients to fade out the caravan leader character if present in their current mission
            network.SendAll(new NetworkFadeOutNewCaravanLeader(obj.What.CaravanLeaderId));
        });
    }
    
    private void Handle_NetworkFadeOutNewCaravanLeader(MessagePayload<NetworkFadeOutNewCaravanLeader> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!TryGetCaravanConversationsBehavior(out var caravanConversationsBehavior)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.CaravanLeaderId, out var caravanLeader)) return;

            // No need to check current mission and if character in mission, vanilla already implements these checks
            caravanConversationsBehavior.FadeOutSelectedCaravanCompanionInMission(caravanLeader.CharacterObject);
        });
    }

    private bool TryGetCaravanConversationsBehavior(out CaravanConversationsCampaignBehavior caravanConversationsBehavior)
    {
        caravanConversationsBehavior = Campaign.Current?.GetCampaignBehavior<CaravanConversationsCampaignBehavior>();
        if (caravanConversationsBehavior != null) return true;

        Logger.Debug("Skipping caravan conversation update because the campaign behavior is unavailable.");
        return false;
    }
}
