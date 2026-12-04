using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Companions.Interfaces;
using GameInterface.Services.Companions.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Handlers;

internal class CompanionsInitializationHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CompanionsInitializationHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly ISessionCompanionPlayerDataInterface sessionCompanionPlayerDataInterface;

    private CompanionPlayerData companionPlayerData;

    public CompanionsInitializationHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        ISessionCompanionPlayerDataInterface sessionCompanionPlayerDataInterface)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.sessionCompanionPlayerDataInterface = sessionCompanionPlayerDataInterface;

        messageBroker.Subscribe<InitializeClientCompanionData>(Handle_InitializeClientCompanionData);
        messageBroker.Subscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
        messageBroker.Subscribe<NetworkInitializeServerCompanionDataKeys>(Handle_NetworkInitializeServerCompanionDataKeys);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<InitializeClientCompanionData>(Handle_InitializeClientCompanionData);
        messageBroker.Unsubscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
        messageBroker.Unsubscribe<NetworkInitializeServerCompanionDataKeys>(Handle_NetworkInitializeServerCompanionDataKeys);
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

        network.SendAll(new NetworkInitializeServerCompanionDataKeys(playerHeroId));
    }

    private void Handle_NetworkInitializeServerCompanionDataKeys(MessagePayload<NetworkInitializeServerCompanionDataKeys> obj)
    {
        GameThread.RunSafe(() =>
        {
            sessionCompanionPlayerDataInterface.AddPlayerKeys(obj.What.PlayerHeroId);
        });
    }

    private Grievance GetCurrentGrievance(string playerHeroId)
    {
        Grievance grievance = null;

        // Null and key check for players without existing companion data
        if (companionPlayerData?.PlayerCurrentGrievanceData?.TryGetValue(playerHeroId, out var grievanceData) != true) return grievance;

        if (!objectManager.TryGetObjectWithLogging<Hero>(grievanceData.GrievingHeroId, out var grievingHero)) return grievance;

        grievance = new Grievance(grievingHero, new CampaignTime(grievanceData.NumTicks), grievanceData.grievanceType)
        {
            HasBeenSettled = grievanceData.HasBeenSettled,
            Count = grievanceData.Count,
            HaveGrievance = grievanceData.HaveGrievance
        };

        return grievance;
    }
}
