using GameInterface.Services.Companions.Data;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Interfaces;

public interface IGrievanceInterface : IGameAbstraction
{
    bool TryConvertGrievanceDataToGrievance(GrievanceData data, out Grievance grievance);
    bool TryConvertGrievanceToGrievanceData(Grievance grievance, out GrievanceData data);
}

internal class GrievanceInterface : IGrievanceInterface
{
    private readonly IObjectManager objectManager;

    public GrievanceInterface(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public bool TryConvertGrievanceDataToGrievance(GrievanceData data, out Grievance grievance)
    {
        grievance = null;
        if (data == null) return true;

        if (!objectManager.TryGetObjectWithLogging<Hero>(data.GrievingHeroId, out var grievingHero)) return false;

        grievance = new Grievance(grievingHero, new CampaignTime(data.NextGrievanceTimeTicks), data.TypeOfGrievance)
        {
            HasBeenSettled = data.HasBeenSettled,
            Count = data.Count,
            HaveGrievance = data.HaveGrievance
        };

        return true;
    }

    public bool TryConvertGrievanceToGrievanceData(Grievance grievance, out GrievanceData data)
    {
        data = null;
        if (grievance == null) return true;

        if (!objectManager.TryGetIdWithLogging(grievance.GrievingHero, out var grievingHeroId)) return false;

        data = new GrievanceData(
            grievance.HaveGrievance,
            grievingHeroId,
            grievance.NextGrievanceTime._numTicks,
            grievance.TypeOfGrievance,
            grievance.HasBeenSettled,
            grievance.Count
        );

        return true;
    }
}