using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>Positive survivor health. Death and removal still go through the battle casualty path.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyHealth : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly Guid AgentId;
    [ProtoMember(3)] public readonly float Health;
    [ProtoMember(4)] public readonly float Damage;
    [ProtoMember(5)] public readonly long Revision;

    public NetworkArmyHealth(string instanceId, Guid agentId, float health, float damage, long revision)
    {
        InstanceId = instanceId;
        AgentId = agentId;
        Health = health;
        Damage = damage;
        Revision = revision;
    }
}
