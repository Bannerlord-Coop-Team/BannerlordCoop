using GameInterface.Services.BloodFeuds.Data;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Library;

namespace GameInterface.Services.BloodFeuds;

/// <summary>
/// <see cref="ExecutionCampaignBehavior"/>'s execution chances and blood money on plain values, since vanilla reads them off <c>Clan.PlayerClan</c>
/// </summary>
public interface IBloodFeudRules : IGameAbstraction
{
    float PlayerExecutionChance(bool hasBloodFeud, int relation, int mercy);
    float PlayerClanMemberExecutionChance(bool hasBloodFeud, float captivityDays, int relation, int mercy);
    int BloodMoney(BloodFeudData feud);
}

public class BloodFeudRules : IBloodFeudRules
{
    // Vanilla ExecutionCampaignBehavior.CalculatePlayerExecutionProbability
    public float PlayerExecutionChance(bool hasBloodFeud, int relation, int mercy)
    {
        if (hasBloodFeud) return 1f;
        if (relation >= (mercy * 10) - 50) return 0f;

        return MathF.Max(((-relation * 0.3f) - (mercy * 5f)) * 0.01f, 0f);
    }

    // Vanilla ExecutionCampaignBehavior.CalculatePlayerClanMemberExecutionProbability
    public float PlayerClanMemberExecutionChance(bool hasBloodFeud, float captivityDays, int relation, int mercy)
    {
        if (hasBloodFeud)
        {
            float chance = MBMath.ClampFloat(captivityDays * 0.1f, 0f, 1f);
            return chance * chance;
        }

        if (relation > ExecutionCampaignBehavior.PlayerExecutionRelationThreshold) return 0f;

        return MathF.Max(((-relation * 0.3f) - (mercy * 5f)) * 0.01f, 0f);
    }

    // Vanilla ExecutionCampaignBehavior.GetBloodMoneyForPlayerToPayAgainstClan
    public int BloodMoney(BloodFeudData feud)
    {
        int bloodMoney = 5000;
        if (feud.ExecutionsDoneCount < feud.ExecutionsReceivedCount)
        {
            bloodMoney += 50000 * (feud.ExecutionsReceivedCount - feud.ExecutionsDoneCount);
        }
        return bloodMoney;
    }
}
