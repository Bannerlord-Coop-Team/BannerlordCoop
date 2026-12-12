using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>
/// Sent last on the ordered relay and first on the direct connection. Each promotion has its own id
/// so a late marker from a previous connection cannot release this connection's traffic.
/// </summary>
[ProtoContract]
internal readonly struct NetworkMissionRelayBarrier : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly Guid Id;

    public NetworkMissionRelayBarrier(string controllerId, Guid id)
    {
        ControllerId = controllerId;
        Id = id;
    }
}
