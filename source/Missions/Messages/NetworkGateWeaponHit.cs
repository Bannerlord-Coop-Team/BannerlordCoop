using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// An agent's melee hit on a gate, sent to the battle host for authoritative damage.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkGateWeaponHit : IEvent
{
    [ProtoMember(1)]
    public int GateId { get; }
    [ProtoMember(2)]
    public int Damage { get; }
    [ProtoMember(3)]
    public int HostEpoch { get; }
    [ProtoMember(4)]
    public string WeaponItemId { get; }
    [ProtoMember(5)]
    public int WeaponUsageIndex { get; }

    public NetworkGateWeaponHit(int gateId, int damage, int hostEpoch, string weaponItemId, int weaponUsageIndex)
    {
        GateId = gateId;
        Damage = damage;
        HostEpoch = hostEpoch;
        WeaponItemId = weaponItemId;
        WeaponUsageIndex = weaponUsageIndex;
    }
}
