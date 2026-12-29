using static TaleWorlds.CampaignSystem.Actions.ChangeBloodFeudStateAction;

namespace GameInterface.Services.BloodFeuds.Data;

/// <summary>
/// <see cref="ChangeBloodFeudActionDetail"/> plus the trade agreement player clans settle a feud with, which vanilla has no detail for
/// </summary>
public enum BloodFeudChangeDetail
{
    SettledByRelationIncrease,
    SettledByRansomPayment,
    StartedByPlayerExecuteAHero,
    StartedByAIExecutePlayerRelative,
    SettledByAgreement,
}

public static class BloodFeudChangeDetailExtensions
{
    public static bool IsStart(this BloodFeudChangeDetail detail)
    {
        return detail == BloodFeudChangeDetail.StartedByPlayerExecuteAHero || detail == BloodFeudChangeDetail.StartedByAIExecutePlayerRelative;
    }
}
