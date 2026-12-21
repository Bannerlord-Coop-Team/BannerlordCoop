using Coop.Api.Messaging;
using GameInterface.Services.Companions.Interfaces;
using GameInterface.Services.Companions.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Handlers;

internal class CompanionsInitializationHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IGrievanceInterface grievanceInterface;

    private CompanionPlayerData companionPlayerData;

    public CompanionsInitializationHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IGrievanceInterface grievanceInterface)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.grievanceInterface = grievanceInterface;

        messageBroker.Subscribe<InitializeClientCompanionData>(Handle_InitializeClientCompanionData);
        messageBroker.Subscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<InitializeClientCompanionData>(Handle_InitializeClientCompanionData);
        messageBroker.Unsubscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
    }

    private void Handle_InitializeClientCompanionData(MessagePayload<InitializeClientCompanionData> obj)
    {
        companionPlayerData = obj.What.CompanionPlayerData;
    }

    // Need to load companion data when the hero changes for the player
    private void Handle_PlayerHeroChanged(MessagePayload<PlayerHeroChanged> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.NewHero, out string playerHeroId)) return;

        CompanionGrievanceBehavior companionGrievanceBehavior = Campaign.Current.GetCampaignBehavior<CompanionGrievanceBehavior>();

        // _heroGrievances and _nextGrievableTimeForComplaintType don't need to be replicated to clients. Both managed only on server
        companionGrievanceBehavior._currentGrievance = GetCurrentGrievance(playerHeroId);
    }

    private Grievance GetCurrentGrievance(string playerHeroId)
    {
        // Null and key check for players without existing companion data
        if (companionPlayerData?.PlayerCurrentGrievanceData?.TryGetValue(playerHeroId, out var grievanceData) != true) return null;

        grievanceInterface.TryConvertGrievanceDataToGrievance(grievanceData, out var grievance);

        return grievance;
    }
}
