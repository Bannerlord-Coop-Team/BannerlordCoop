using GameInterface.Services.Companions.Data;
using ProtoBuf;
using System.Collections.Generic;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions;

/// <summary>
/// Stores companion data per player hero.
/// Includes just companion grievance data for now.
/// Expand with any vanilla companion features added in future.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class CompanionPlayerData
{
    // Dictionary<PlayerHeroId, Dictionary<CompanionHeroId, GrievanceEnum>>
    [ProtoMember(1)]
    public Dictionary<string, Dictionary<string, GrievanceData>> PlayerHeroGrievances { get; }

    // Dictionary<PlayerHeroId, CurrentGrievanceData>
    [ProtoMember(2)]
    public Dictionary<string, GrievanceData> PlayerCurrentGrievanceData { get; }

    // Dictionary<PlayerHeroId, Dictionary<GrievanceTypeEnumIndex, numTicks>>
    [ProtoMember(3)]
    public Dictionary<string, Dictionary<GrievanceType, long>> PlayerNextGrievableTimeForComplaintType { get; }

    public CompanionPlayerData(
        Dictionary<string, Dictionary<string, GrievanceData>> playerHeroGrievances,
        Dictionary<string, GrievanceData> playerCurrentGrievanceData,
        Dictionary<string, Dictionary<GrievanceType, long>> playerNextGrievableTimeForComplaintType)
    {
        PlayerHeroGrievances = playerHeroGrievances;
        PlayerCurrentGrievanceData = playerCurrentGrievanceData;
        PlayerNextGrievableTimeForComplaintType = playerNextGrievableTimeForComplaintType;
    }
}