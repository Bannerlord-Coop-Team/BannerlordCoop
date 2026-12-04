using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Companions.Interfaces;
using GameInterface.Services.Companions.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Companions.Handlers;

internal class CompanionGrievanceBehaviorHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CompanionGrievanceBehaviorHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly ICompanionGrievanceBehaviorInterface companionGrievanceBehaviorInterface;
    private readonly IGrievanceInterface grievanceInterface;

    public CompanionGrievanceBehaviorHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        ICompanionGrievanceBehaviorInterface companionGrievanceBehaviorInterface,
        IGrievanceInterface grievanceInterface)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.companionGrievanceBehaviorInterface = companionGrievanceBehaviorInterface;
        this.grievanceInterface = grievanceInterface;
        messageBroker.Subscribe<OpenGrievanceConversation>(Handle_OpenGrievanceConversation);
        messageBroker.Subscribe<NetworkOpenGrievanceConversation>(Handle_NetworkOpenGrievanceConversation);
        messageBroker.Subscribe<NetworkConversationOpenedSuccessfully>(Handle_NetworkConversationOpenedSuccessfully);

        messageBroker.Subscribe<AcceptGrievanceConsequence>(Handle_AcceptGrievanceConsequence);
        messageBroker.Subscribe<NetworkAcceptGrievanceConsequence>(Handle_NetworkAcceptGrievanceConsequence);

        messageBroker.Subscribe<GrievanceConsequence>(Handle_GrievanceConsequence);
        messageBroker.Subscribe<NetworkGrievanceConsequence>(Handle_NetworkGrievanceConsequence);

        messageBroker.Subscribe<RejectGrievanceConsequence>(Handle_RejectGrievanceConsequence);
        messageBroker.Subscribe<NetworkRejectGrievanceConsequence>(Handle_NetworkRejectGrievanceConsequence);

        messageBroker.Subscribe<NetworkClearCurrentGrievance>(Handle_NetworkClearCurrentGrievance);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<OpenGrievanceConversation>(Handle_OpenGrievanceConversation);
        messageBroker.Unsubscribe<NetworkOpenGrievanceConversation>(Handle_NetworkOpenGrievanceConversation);
        messageBroker.Unsubscribe<NetworkConversationOpenedSuccessfully>(Handle_NetworkConversationOpenedSuccessfully);

        messageBroker.Unsubscribe<AcceptGrievanceConsequence>(Handle_AcceptGrievanceConsequence);
        messageBroker.Unsubscribe<NetworkAcceptGrievanceConsequence>(Handle_NetworkAcceptGrievanceConsequence);

        messageBroker.Unsubscribe<GrievanceConsequence>(Handle_GrievanceConsequence);
        messageBroker.Unsubscribe<NetworkGrievanceConsequence>(Handle_NetworkGrievanceConsequence);

        messageBroker.Unsubscribe<RejectGrievanceConsequence>(Handle_RejectGrievanceConsequence);
        messageBroker.Unsubscribe<NetworkRejectGrievanceConsequence>(Handle_NetworkRejectGrievanceConsequence);

        messageBroker.Unsubscribe<NetworkClearCurrentGrievance>(Handle_NetworkClearCurrentGrievance);
    }

    private void Handle_OpenGrievanceConversation(MessagePayload<OpenGrievanceConversation> obj)
    {
        var data = obj.What;

        if (!playerManager.TryGetPlayer(data.PlayerHero, out var player)) return;
        if (!playerManager.TryGetPeer(player.ControllerId, out var peer)) return;

        if (!grievanceInterface.TryConvertGrievanceToGrievanceData(data.Grievance, out var grievanceData)) return;

        var message = new NetworkOpenGrievanceConversation(player.HeroId, grievanceData);
        network.Send(peer, message);
    }

    private void Handle_NetworkOpenGrievanceConversation(MessagePayload<NetworkOpenGrievanceConversation> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!grievanceInterface.TryConvertGrievanceDataToGrievance(data.GrievanceData, out var grievance)) return;

            if (!companionGrievanceBehaviorInterface.TryOpenConversation(grievance)) return;

            network.SendAll(new NetworkConversationOpenedSuccessfully(data.PlayerHeroId));
        });
    }

    private void Handle_NetworkConversationOpenedSuccessfully(MessagePayload<NetworkConversationOpenedSuccessfully> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.PlayerHeroId, out var playerHero)) return;

            companionGrievanceBehaviorInterface.SetClientConversationActive(playerHero, true);
        });
    }

    private void Handle_AcceptGrievanceConsequence(MessagePayload<AcceptGrievanceConsequence> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;

        var message = new NetworkAcceptGrievanceConsequence(mainHeroId);
        network.SendAll(message);
    }

    private void Handle_NetworkAcceptGrievanceConsequence(MessagePayload<NetworkAcceptGrievanceConsequence> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;

            companionGrievanceBehaviorInterface.CompanionGrievanceAcceptedConsequence(mainHero, data.MainHeroId);
            network.Send(obj.Who as NetPeer, new NetworkClearCurrentGrievance());
        });
    }

    private void Handle_GrievanceConsequence(MessagePayload<GrievanceConsequence> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;

        var message = new NetworkGrievanceConsequence(mainHeroId);
        network.SendAll(message);
    }

    private void Handle_NetworkGrievanceConsequence(MessagePayload<NetworkGrievanceConsequence> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;

            companionGrievanceBehaviorInterface.CompanionGrievanceConsequence(mainHero, data.MainHeroId);
            network.Send(obj.Who as NetPeer, new NetworkClearCurrentGrievance());
        });
    }

    private void Handle_RejectGrievanceConsequence(MessagePayload<RejectGrievanceConsequence> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;

        var message = new NetworkRejectGrievanceConsequence(mainHeroId);
        network.SendAll(message);
    }

    private void Handle_NetworkRejectGrievanceConsequence(MessagePayload<NetworkRejectGrievanceConsequence> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;

            companionGrievanceBehaviorInterface.CompanionGrievanceRejectedConsequence(mainHero, data.MainHeroId);
            network.Send(obj.Who as NetPeer, new NetworkClearCurrentGrievance());
        });
    }

    private void Handle_NetworkClearCurrentGrievance(MessagePayload<NetworkClearCurrentGrievance> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            companionGrievanceBehaviorInterface.ClearCurrentGrievance();
        });
    }
}
