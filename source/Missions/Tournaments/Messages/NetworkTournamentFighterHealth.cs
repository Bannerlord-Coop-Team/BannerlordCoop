using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Tournaments.Messages;

/// <summary>The tournament host's answer to a blow that left its fighter standing.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NetworkTournamentFighterHealth : IEvent
{
    [ProtoMember(1)] public readonly string SessionId;
    [ProtoMember(2)] public readonly string MatchId;
    [ProtoMember(3)] public readonly string HostControllerId;
    [ProtoMember(4)] public readonly Guid AgentId;
    [ProtoMember(5)] public readonly string DamageOriginControllerId;
    [ProtoMember(6)] public readonly long DamageSequence;
    [ProtoMember(7)] public readonly float HealthBefore;
    [ProtoMember(8)] public readonly float Health;
    [ProtoMember(9)] public readonly long Revision;

    public NetworkTournamentFighterHealth(
        NetworkApplyTournamentDamage damage, string hostControllerId, float healthBefore, float health)
    {
        SessionId = damage.SessionId;
        MatchId = damage.MatchId;
        Revision = damage.Revision;
        HostControllerId = hostControllerId;
        AgentId = damage.VictimAgentId;
        DamageOriginControllerId = damage.OriginControllerId;
        DamageSequence = damage.Sequence;
        HealthBefore = healthBefore;
        Health = health;
    }
}
