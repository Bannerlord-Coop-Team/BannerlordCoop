using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>One admission for all characters in a scripted encounter. Only the requester gets the reply.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NetworkLocationCharacters : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly Guid RequestId;
    [ProtoMember(3)] public readonly string[] CharacterIds;
    [ProtoMember(4)] public readonly bool Approved;

    public NetworkLocationCharacters(string instanceId, Guid requestId, string[] characterIds, bool approved = false)
    {
        InstanceId = instanceId;
        RequestId = requestId;
        CharacterIds = characterIds;
        Approved = approved;
    }
}
