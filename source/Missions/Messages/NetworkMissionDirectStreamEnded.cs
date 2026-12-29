using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>
/// Marks the end of a direct stream and reports how many ordered payloads followed its start marker.
/// </summary>
[ProtoContract]
internal readonly struct NetworkMissionDirectStreamEnded : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly Guid Id;

    [ProtoMember(3)]
    public readonly long PayloadCount;

    public NetworkMissionDirectStreamEnded(string controllerId, Guid id, long payloadCount)
    {
        ControllerId = controllerId;
        Id = id;
        PayloadCount = payloadCount;
    }
}
