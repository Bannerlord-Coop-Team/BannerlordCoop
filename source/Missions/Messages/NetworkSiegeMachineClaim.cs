using Common.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// Peer → mission host: claim a siege machine's simulation (our player manned it), or release it
/// back (nothing of ours has used it for a while). The host arbitrates and answers with
/// <see cref="NetworkSiegeMachineAuthority"/>.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkSiegeMachineClaim : IEvent
{
    [ProtoMember(1)]
    public readonly int MachineId;
    [ProtoMember(2)]
    public readonly string ControllerId;
    [ProtoMember(3)]
    public readonly bool IsRelease;
    [ProtoMember(4)]
    public readonly SiegeLadderPose LadderPose;
    [ProtoMember(5)]
    public readonly int HostEpoch;
    [ProtoMember(6)]
    public readonly int AuthorityRevision;

    public NetworkSiegeMachineClaim(int machineId, string controllerId, bool isRelease,
        SiegeLadderPose ladderPose = null, int hostEpoch = 0, int authorityRevision = 0)
    {
        MachineId = machineId;
        ControllerId = controllerId;
        IsRelease = isRelease;
        LadderPose = ladderPose;
        HostEpoch = hostEpoch;
        AuthorityRevision = authorityRevision;
    }
}
