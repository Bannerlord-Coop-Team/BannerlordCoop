using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>Marks the start of a direct stream on both routes.</summary>
[ProtoContract]
internal readonly struct NetworkMissionDirectStreamStarted : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly Guid Id;

    public NetworkMissionDirectStreamStarted(string controllerId, Guid id)
    {
        ControllerId = controllerId;
        Id = id;
    }
}
