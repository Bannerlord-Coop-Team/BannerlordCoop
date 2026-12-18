using Common.Messaging;
using ProtoBuf;
using System;
using TaleWorlds.Library;

namespace Missions.Messages;

/// <summary>
/// Attacker's node to every peer that doesn't own the victim: where a replayed missile landed, so its
/// projectile ends at the hit. The victim's owner reads the same from <see cref="NetworkApplyBattleDamage"/>.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkMissileImpactHint : IEvent
{
    [ProtoMember(1)]
    public Guid AttackerAgentId { get; }
    [ProtoMember(2)]
    public long MissileShotSequence { get; }
    [ProtoMember(3)]
    public Guid VictimAgentId { get; }
    /// <summary>True when the missile hit <see cref="VictimAgentId"/>'s mount, not the rider itself.</summary>
    [ProtoMember(4)]
    public bool IsMount { get; }
    [ProtoMember(5)]
    public Vec3 ImpactVelocity { get; }

    public NetworkMissileImpactHint(Guid attackerAgentId, long missileShotSequence, Guid victimAgentId,
        bool isMount, Vec3 impactVelocity)
    {
        AttackerAgentId = attackerAgentId;
        MissileShotSequence = missileShotSequence;
        VictimAgentId = victimAgentId;
        IsMount = isMount;
        ImpactVelocity = impactVelocity;
    }
}
