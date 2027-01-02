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
    public readonly long NextGrievanceTimeTicks;

    [ProtoMember(4)]
    public readonly GrievanceType TypeOfGrievance;

    [ProtoMember(5)]
    public readonly bool HasBeenSettled;

    [ProtoMember(6)]
    public readonly int Count;

    public GrievanceData(
        bool haveGrievance,
        string grievingHeroId,
        long nextGrievanceTimeTicks,
        GrievanceType typeOfGrievance,
        bool hasBeenSettled,
        int count)
    {
        HaveGrievance = haveGrievance;
        GrievingHeroId = grievingHeroId;
        NextGrievanceTimeTicks = nextGrievanceTimeTicks;
        TypeOfGrievance = typeOfGrievance;
        HasBeenSettled = hasBeenSettled;
        Count = count;
    }
}
