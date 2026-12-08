using Common.Logging;
using GameInterface.CoopSessionData;
using GameInterface.Services.Companions.Data;
using GameInterface.Services.ObjectManager;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Interfaces;

public interface ISessionCompanionPlayerDataInterface : IGameAbstraction
{
    void UpdateGrievance(string playerHeroId, Grievance grievance);
    bool TryGetHeroGrievances(string playerHeroId, out Dictionary<Hero, Grievance> heroGrievances);
    void AddHeroGrievance(string playerHeroId, Grievance grievance);
    bool TryGetCurrentGrievance(string playerHeroId, out Grievance grievance);
    void SetCurrentGrievance(string playerHeroId, Grievance grievance);
    void ClearCurrentGrievance(Hero playerHero);
    CampaignTime GetNextGrievableTimeForComplaintType(string playerHeroId, GrievanceType type);
    void SetNextGrievableTimeForComplaintType(string playerHeroId, GrievanceType type, CampaignTime time);
    void AddPlayerKeys(string playerHeroId);
}

internal class SessionCompanionPlayerDataInterface : ISessionCompanionPlayerDataInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<SessionCompanionPlayerDataInterface>();
    private readonly ICoopSessionProvider coopSessionProvider;
    private readonly IObjectManager objectManager;
    private readonly IGrievanceInterface grievanceInterface;

    private CompanionPlayerData CompanionPlayerData => coopSessionProvider.CoopSession.CompanionPlayerData;

    public SessionCompanionPlayerDataInterface(
        ICoopSessionProvider coopSessionProvider,
        IObjectManager objectManager,
        IGrievanceInterface grievanceInterface)
    {
        this.coopSessionProvider = coopSessionProvider;
        this.objectManager = objectManager;
        this.grievanceInterface = grievanceInterface;
    }

    public void UpdateGrievance(string playerHeroId, Grievance grievance)
    {
        if (!CompanionPlayerData.PlayerHeroGrievances.TryGetValue(playerHeroId, out var heroGrievancesData)) return;
        if (!objectManager.TryGetIdWithLogging(grievance.GrievingHero, out var grievingHeroId)) return;

        if (!grievanceInterface.TryConvertGrievanceToGrievanceData(grievance, out var grievanceData)) return;

        heroGrievancesData[grievingHeroId] = grievanceData;
    }

    public bool TryGetHeroGrievances(string playerHeroId, out Dictionary<Hero, Grievance> heroGrievances)
    {
        heroGrievances = new Dictionary<Hero, Grievance>();

        if (!CompanionPlayerData.PlayerHeroGrievances.TryGetValue(playerHeroId, out var heroGrievancesData)) return false;

        foreach (var heroGrievanceData in heroGrievancesData)
        {
            if (!grievanceInterface.TryConvertGrievanceDataToGrievance(heroGrievanceData.Value, out var grievance)) continue;

            heroGrievances.Add(grievance.GrievingHero, grievance);
        }

        return true;
    }

    public void AddHeroGrievance(string playerHeroId, Grievance grievance)
    {
        if (!grievanceInterface.TryConvertGrievanceToGrievanceData(grievance, out var grievanceData)) return;

        AddPlayerKeys(playerHeroId);
        CompanionPlayerData.PlayerHeroGrievances[playerHeroId].Add(grievanceData.GrievingHeroId, grievanceData);
    }

    public bool TryGetCurrentGrievance(string playerHeroId, out Grievance grievance)
    {
        grievance = null;

        if (!CompanionPlayerData.PlayerCurrentGrievanceData.TryGetValue(playerHeroId, out var currentGrievanceData)) return false;

        if (!grievanceInterface.TryConvertGrievanceDataToGrievance(currentGrievanceData, out grievance)) return false;

        return true;
    }

    public void SetCurrentGrievance(string playerHeroId, Grievance grievance)
    {
        if (!grievanceInterface.TryConvertGrievanceToGrievanceData(grievance, out var grievanceData)) return;

        CompanionPlayerData.PlayerCurrentGrievanceData[playerHeroId] = grievanceData;
    }

    public void ClearCurrentGrievance(Hero playerHero)
    {
        if (!objectManager.TryGetIdWithLogging(playerHero, out var playerHeroId)) return;

        CompanionPlayerData.PlayerCurrentGrievanceData.Remove(playerHeroId);
    }

    public CampaignTime GetNextGrievableTimeForComplaintType(string playerHeroId, GrievanceType type)
    {
        if (!CompanionPlayerData.PlayerNextGrievableTimeForComplaintType.TryGetValue(playerHeroId, out var nextGrievableTimes)) return new();
        if (!nextGrievableTimes.TryGetValue(type, out var numTicks)) return new();

        return new CampaignTime(numTicks);
    }

    public void SetNextGrievableTimeForComplaintType(string playerHeroId, GrievanceType type, CampaignTime time)
    {
        AddPlayerKeys(playerHeroId);
        CompanionPlayerData.PlayerNextGrievableTimeForComplaintType[playerHeroId][type] = time._numTicks;
    }

    public void AddPlayerKeys(string playerHeroId)
    {
        if (CompanionPlayerData == null)
        {
            Logger.Error("CompanionPlayerData was null");
            return;
        }

        if (!CompanionPlayerData.PlayerHeroGrievances.ContainsKey(playerHeroId))
        {
            CompanionPlayerData.PlayerHeroGrievances[playerHeroId] = new Dictionary<string, GrievanceData>();
        }
        if (!CompanionPlayerData.PlayerNextGrievableTimeForComplaintType.ContainsKey(playerHeroId))
        {
            CompanionPlayerData.PlayerNextGrievableTimeForComplaintType[playerHeroId] = new Dictionary<GrievanceType, long>();
        }
    }
}
