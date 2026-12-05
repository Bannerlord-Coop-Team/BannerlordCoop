using Common.Messaging;
using ProtoBuf;
using TaleWorlds.Library;

namespace Missions.Messages;

/// <summary>
/// A simulator's motion anchor, or a full state and pose for catch-up and transfer.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkSiegeLadderAnimationState : IEvent
{
    [ProtoMember(1)]
    public readonly int LadderId;
    [ProtoMember(2)]
    public readonly float AnimationSpeed;
    [ProtoMember(3)]
    public readonly float AnimationProgress;
    /// <summary>SiegeLadder.LadderAnimationState.</summary>
    [ProtoMember(4)]
    public readonly int AnimationState;
    [ProtoMember(5)]
    public readonly float FallAngularSpeed;
    [ProtoMember(6)]
    public readonly MatrixFrame Frame;
    /// <summary>Authority ladder skeleton channel animation index; -1 when no animation is active.</summary>
    [ProtoMember(7)]
    public readonly int AnimationIndex;
    [ProtoMember(8)]
    public readonly int HostEpoch;
    [ProtoMember(9)]
    public readonly string SenderControllerId;
    [ProtoMember(10)]
    public readonly int AuthorityRevision;
    /// <summary>The state to install with a full pose, or -1 for a motion-only anchor.</summary>
    public int LadderState => ladderStateWire - 1;
    [ProtoMember(11)]
    private readonly int ladderStateWire;
    [ProtoMember(12)]
    public readonly int ActionAgentCount;
    [ProtoMember(13)]
    public readonly float LastTargetDotProduct;

    public NetworkSiegeLadderAnimationState(
        int ladderId,
        float animationSpeed,
        float animationProgress,
        int animationState,
        float fallAngularSpeed,
        MatrixFrame frame,
        int animationIndex,
        int hostEpoch = 0,
        string senderControllerId = null,
        int authorityRevision = 0,
        int ladderState = -1,
        int actionAgentCount = 0,
        float lastTargetDotProduct = -1000f)
    {
        LadderId = ladderId;
        AnimationSpeed = animationSpeed;
        AnimationProgress = animationProgress;
        AnimationState = animationState;
        FallAngularSpeed = fallAngularSpeed;
        Frame = frame;
        AnimationIndex = animationIndex;
        HostEpoch = hostEpoch;
        SenderControllerId = senderControllerId;
        AuthorityRevision = authorityRevision;
        ladderStateWire = ladderState + 1;
        ActionAgentCount = actionAgentCount;
        LastTargetDotProduct = lastTargetDotProduct;
    }
}
