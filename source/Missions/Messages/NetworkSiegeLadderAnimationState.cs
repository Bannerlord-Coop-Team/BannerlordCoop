using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// A simulator's motion anchor for a ladder already advancing on observers.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkSiegeLadderAnimationState : IEvent
{
    [ProtoMember(1)]
    public readonly int LadderId;
    [ProtoMember(8)]
    public readonly int HostEpoch;
    [ProtoMember(9)]
    public readonly string SenderControllerId;
    [ProtoMember(10)]
    public readonly int AuthorityRevision;
    [ProtoMember(11)]
    public readonly SiegeLadderMotion Motion;

    public NetworkSiegeLadderAnimationState(int ladderId, SiegeLadderMotion motion,
        int hostEpoch, string senderControllerId, int authorityRevision)
    {
        LadderId = ladderId;
        Motion = motion;
        HostEpoch = hostEpoch;
        SenderControllerId = senderControllerId;
        AuthorityRevision = authorityRevision;
    }
}
