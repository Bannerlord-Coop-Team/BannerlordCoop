using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>
/// Marks the start of a direct stream on both routes. On fallback the relay reports how many
/// ordered payloads were sent through that direct stream.
/// </summary>
[ProtoContract]
internal readonly struct NetworkMissionRelayBarrier : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly Guid Id;

    [ProtoMember(3)]
    public readonly long? DirectPayloadCount;

    public NetworkMissionRelayBarrier(string controllerId, Guid id, long? directPayloadCount = null)
    {
        ControllerId = controllerId;
        Id = id;
        DirectPayloadCount = directPayloadCount;
    }
}
