using ProtoBuf;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Data;

public enum GrievanceConsequenceType
{
    Accept,
    Repeated,
    Rejected
}

[ProtoContract(SkipConstructor = true)]
public class GrievanceData
{
    [ProtoMember(1)]
    public readonly bool HaveGrievance;

    [ProtoMember(2)]
    public readonly string GrievingHeroId;

    [ProtoMember(3)]
    public readonly long NumTicks;

    [ProtoMember(4)]
    public readonly GrievanceType grievanceType;

    [ProtoMember(5)]
    public readonly bool HasBeenSettled;

    [ProtoMember(6)]
    public readonly int Count;

    public GrievanceData(
        bool haveGrievance,
        string grievingHeroId,
        long numTicks,
        GrievanceType grievanceType,
        bool hasBeenSettled,
        int count)
    {
        HaveGrievance = haveGrievance;
        GrievingHeroId = grievingHeroId;
        NumTicks = numTicks;
        this.grievanceType = grievanceType;
        HasBeenSettled = hasBeenSettled;
        Count = count;
    }
}
