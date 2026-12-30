using Coop.Api.Messaging;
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

    public NetworkSiegeMachineClaim(int machineId, string controllerId)
        : this(machineId, controllerId, isRelease: false, hostEpoch: 0, authorityRevision: 0, ladderPose: null)
    {
    }

    public static NetworkSiegeMachineClaim Release(int machineId, string controllerId, int hostEpoch,
        int authorityRevision, SiegeLadderPose ladderPose = null)
        => new(machineId, controllerId, isRelease: true, hostEpoch: hostEpoch,
            authorityRevision: authorityRevision, ladderPose: ladderPose);

    private NetworkSiegeMachineClaim(int machineId, string controllerId, bool isRelease, int hostEpoch,
        int authorityRevision, SiegeLadderPose ladderPose)
    {
        MachineId = machineId;
        ControllerId = controllerId;
        IsRelease = isRelease;
        LadderPose = ladderPose;
        HostEpoch = hostEpoch;
        AuthorityRevision = authorityRevision;
    }
}
