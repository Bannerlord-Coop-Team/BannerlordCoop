using Common.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// A ram hit goes to everyone for damage and hit reactions. Melee hits carry a weapon and go to the
/// battle host for damage. The host's gate snapshots carry the resulting health and destruction.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkGateHit : IEvent
{
    [ProtoMember(1)]
    public int GateId { get; }
    [ProtoMember(2)]
    public int RamId { get; }
    [ProtoMember(3)]
    public int Damage { get; }
    [ProtoMember(4)]
    public string SenderControllerId { get; }
    [ProtoMember(5)]
    public int HostEpoch { get; }
    [ProtoMember(6)]
    public int AuthorityRevision { get; }

    [ProtoMember(7)]
    public string WeaponItemId { get; }
    [ProtoMember(8)]
    public int WeaponUsageIndex { get; }

    public NetworkGateHit(
        int gateId,
        int ramId,
        int damage,
        string senderControllerId,
        int hostEpoch,
        int authorityRevision,
        string weaponItemId = null,
        int weaponUsageIndex = 0)
    {
        GateId = gateId;
        RamId = ramId;
        Damage = damage;
        SenderControllerId = senderControllerId;
        HostEpoch = hostEpoch;
        AuthorityRevision = authorityRevision;
        WeaponItemId = weaponItemId;
        WeaponUsageIndex = weaponUsageIndex;
    }
}
