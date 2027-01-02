using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// Mission host → peers: who simulates a siege machine. Broadcast on every claim change and
/// replayed to joiners; appliers are idempotent.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkSiegeMachineAuthority : IEvent
{
    [ProtoMember(1)]
    public readonly int MachineId;
    /// <summary>Owning controller; empty hands the machine back to the mission host.</summary>
    [ProtoMember(2)]
    public readonly string ControllerId;
    /// <summary>
    /// BR-102: the arbitrating host's epoch for this battle. Receivers drop an authority decision
    /// stamped by an earlier hosting generation (a deposed host still arbitrating in flight across a
    /// migration); 0 = unstamped (sender had no assignment yet), always accepted.
    /// </summary>
    [ProtoMember(3)]
    public readonly int HostEpoch;
    /// <summary>Monotonic per-machine claim generation assigned by the mission host.</summary>
    [ProtoMember(4)]
    public readonly int AuthorityRevision;
    /// <summary>Controller that issued this host-authority decision.</summary>
    [ProtoMember(5)]
    public readonly string SenderControllerId;

    /// <summary>Simulator-owned reserve for a stone pile or ballista.</summary>
    [ProtoMember(6)]
    public readonly int StoneAmmo;
    [ProtoMember(7)]
    public readonly bool HasStoneAmmo;
    [ProtoMember(8)]
    public readonly SiegeLadderPose LadderPose;

    /// <summary>
    /// A pickup buffered before the machine registers expires if this peer becomes host.
    /// Carry the count on the grant in case the old host leaves before its next snapshot.
    /// Zero on the wire means no finite supply was sent.
    /// </summary>
    public int BoulderAmmo => boulderAmmoWire - 1;
    [ProtoMember(9)]
    private readonly int boulderAmmoWire;

    /// <summary>Last simulator state, independent of the loose ammunition count. Absent on older grants.</summary>
    public int WeaponState => weaponStateWire - 1;
    [ProtoMember(10)]
    private readonly int weaponStateWire;

    public NetworkSiegeMachineAuthority(
        int machineId,
        string controllerId,
        int hostEpoch = 0,
        int authorityRevision = 0,
        string senderControllerId = null,
        int stoneAmmo = -1,
        SiegeLadderPose ladderPose = null,
        int boulderAmmo = -1,
        int weaponState = -1)
    {
        MachineId = machineId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        AuthorityRevision = authorityRevision;
        SenderControllerId = senderControllerId;
        StoneAmmo = stoneAmmo;
        HasStoneAmmo = stoneAmmo >= 0;
        LadderPose = ladderPose;
        boulderAmmoWire = boulderAmmo + 1;
        weaponStateWire = weaponState + 1;
    }
}
