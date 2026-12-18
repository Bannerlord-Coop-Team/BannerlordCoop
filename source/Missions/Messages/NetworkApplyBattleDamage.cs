using Common.Messaging;
using ProtoBuf;
using System;
using TaleWorlds.MountAndBlade;

namespace Missions.Messages;

/// <summary>
/// Attacker's node to the victim's owner over the mesh: a local troop hit a puppet, so its owner replays the
/// resolved blow through <c>Agent.RegisterBlow</c>. Other peers get a
/// <see cref="Missiles.Message.NetworkMissileImpactHint"/> when a tracked missile hit.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkApplyBattleDamage : IEvent
{
    [ProtoMember(1)]
    public Guid VictimAgentId { get; }
    /// <summary>Network id of the attacker, or <see cref="Guid.Empty"/> if it couldn't be resolved.</summary>
    [ProtoMember(2)]
    public Guid AttackerAgentId { get; }
    [ProtoMember(3)]
    public BattleDamageData DamageData { get; }
    /// <summary>True when the blow targets <see cref="VictimAgentId"/>'s mount, not the rider itself.</summary>
    [ProtoMember(5)]
    public bool IsMount { get; }
    /// <summary>Identity of the exact missile launch that produced this blow.</summary>
    [ProtoMember(6)]
    public long MissileShotSequence { get; }
    [ProtoMember(7)]
    public bool IsMissile { get; }
    // ProtoMember 8 carried the full missile WeaponComponentData; don't reuse it.
    [ProtoMember(9)]
    public string SourceControllerId { get; }
    /// <summary>Object-manager id of the missile's item; the owner resolves it with <see cref="MissileUsageIndex"/> to the weapon vanilla's hit reward uses.</summary>
    [ProtoMember(10)]
    public string MissileItemId { get; }
    /// <summary>Index of the missile's weapon usage in its item's <c>Weapons</c>; ignored when <see cref="MissileItemId"/> is null.</summary>
    [ProtoMember(11)]
    public int MissileUsageIndex { get; }

    // An army transfer may cross this blow. Only the addressed simulator may apply or forward it.
    [ProtoMember(12)]
    public string VictimControllerId { get; private set; }
    [ProtoMember(13)]
    public long VictimRevision { get; private set; }

    internal NetworkApplyBattleDamage ForAuthority(CoopAgentInfo victim)
    {
        var routed = (NetworkApplyBattleDamage)MemberwiseClone();
        routed.VictimControllerId = victim.CurrentAuthority;
        routed.VictimRevision = victim.AuthorityRevision;
        return routed;
    }

    [ProtoIgnore]
    public Blow Blow { get; private set; }
    [ProtoIgnore]
    public AttackCollisionData CollisionData { get; private set; }

    public NetworkApplyBattleDamage(
        Guid victimAgentId,
        Guid attackerAgentId,
        BattleDamageData damageData,
        bool isMissile,
        bool isMount = false,
        long missileShotSequence = 0,
        string missileItemId = null,
        int missileUsageIndex = 0,
        string sourceControllerId = null)
    {
        VictimAgentId = victimAgentId;
        AttackerAgentId = attackerAgentId;
        DamageData = damageData;
        IsMount = isMount;
        MissileShotSequence = missileShotSequence;
        IsMissile = isMissile;
        MissileItemId = missileItemId;
        MissileUsageIndex = missileUsageIndex;
        SourceControllerId = sourceControllerId;
    }

    internal void AttachDecodedData(Blow blow, AttackCollisionData collisionData)
    {
        Blow = blow;
        CollisionData = collisionData;
    }
}
