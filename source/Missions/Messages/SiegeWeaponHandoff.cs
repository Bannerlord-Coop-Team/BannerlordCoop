using ProtoBuf;
using TaleWorlds.MountAndBlade;

namespace Missions.Messages;

/// <summary>The simulator's final load and reload state. The mission host tracks the boulder pile separately.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed record SiegeWeaponHandoff(
    [property: ProtoMember(1)] RangedSiegeWeapon.WeaponState State,
    [property: ProtoMember(2)] int BoltCount,
    [property: ProtoMember(3)] string MissileItemId,
    [property: ProtoMember(4)] int ProjectileIndex);
