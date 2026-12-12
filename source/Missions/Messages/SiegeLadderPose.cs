using ProtoBuf;
using TaleWorlds.Library;

namespace Missions.Messages;

/// <summary>The moving frame and skeleton state captured by the ladder simulator.</summary>
[ProtoContract]
public readonly record struct SiegeLadderMotion(
    [property: ProtoMember(1)] float AnimationSpeed,
    [property: ProtoMember(2)] float AnimationProgress,
    [property: ProtoMember(3)] int AnimationState,
    [property: ProtoMember(4)] float FallAngularSpeed,
    [property: ProtoMember(5)] MatrixFrame Frame,
    [property: ProtoMember(6)] int AnimationIndex,
    [property: ProtoMember(7)] float LastTargetDotProduct,
    [property: ProtoMember(8)] Vec3 LocalSmoothStepTarget = default);

/// <summary>A complete ladder pose for a join or simulator transfer. Its enclosing message identifies the authority.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed record SiegeLadderPose(
    [property: ProtoMember(1)] SiegeLadderMotion Motion,
    [property: ProtoMember(2)] int State,
    [property: ProtoMember(3)] int ActionAgentCount);
