using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>
/// Sent by a client to the server as it enters a mission instance, so the server can map the client's
/// controller to the connection it arrived on for the relay fallback.
/// <para>
/// <see cref="InstanceId"/> is the client-derived instance id and has two forms, both opaque to the
/// server: a location (<c>Settlement.StringId</c> + <c>Location.StringId</c>) or a map event
/// (<c>MapEvent.StringId</c>). It MUST match the id the same client uses for its NAT-punch request, or the
/// relay context and the punch endpoints end up in different instances.
/// </para>
/// <para>
/// <see cref="Generation"/> is the client's mission generation for this entry, echoed in the server's relay entry barrier
/// so the client can ignore a barrier that marks an earlier visit.
/// </para>
/// <para>
/// <see cref="StartReservationId"/> names the battle start this entry comes from. It is empty where no start names one: in
/// locations, tournaments and naval raids.
/// </para>
/// </summary>
[ProtoContract]
public readonly struct NetworkMissionEntered : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly string InstanceId;

    [ProtoMember(3)]
    public readonly int Generation;

    [ProtoMember(4)]
    public readonly Guid StartReservationId;

    // Names the entering controller, the instance, the client's mission generation and the start for this entry.
    public NetworkMissionEntered(string controllerId, string instanceId, int generation, Guid startReservationId = default)
    {
        ControllerId = controllerId;
        InstanceId = instanceId;
        Generation = generation;
        StartReservationId = startReservationId;
    }
}
