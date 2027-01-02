using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>A fresh population gives the same alley slot or hero a different mission agent id.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct LocationFightMember
{
    [ProtoMember(1)] public readonly Guid AgentId;
    [ProtoMember(2)] public readonly string Key;
    [ProtoMember(3)] public readonly string AlleyId;

    public LocationFightMember(Guid agentId, string key, string alleyId = null)
    {
        AgentId = agentId;
        Key = key;
        AlleyId = alleyId;
    }
}

/// <summary>Host population barrier and server catch-up for fights which finished while a member loaded.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NetworkLocationFightRoster : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly LocationFightMember[] Members;
    [ProtoMember(3)] public readonly LocationFighter[] Results;

    public NetworkLocationFightRoster(string instanceId, LocationFightMember[] members, LocationFighter[] results = null)
    {
        InstanceId = instanceId;
        Members = members;
        Results = results;
    }
}
