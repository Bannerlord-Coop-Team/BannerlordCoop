using Common.PacketHandlers;
using LiteNetLib;
using ProtoBuf;
using System;

namespace Common.Network;

/// <summary>
/// Relay-fallback envelope. When a direct NAT punch between peers fails, a peer sends this to the server naming
/// the target in <see cref="ControllerId"/>; the server forwards <see cref="Payload"/> to that controller's
/// connection in the same envelope, with <see cref="ControllerId"/> naming the source instead.
/// <para>
/// <see cref="Payload"/> is the <b>already-serialized</b> inner <see cref="IPacket"/> (raw bytes) so the
/// server relays it verbatim without deserializing — it only needs the instance + controller to route.
/// (The serializer maps concrete top-level types by id and has no <c>[ProtoInclude]</c> for
/// <see cref="IPacket"/>, so a nested polymorphic packet could not round-trip anyway.)
/// </para>
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RelayPacket : IPacket
{
    public PacketType PacketType => PacketType.Relay;

    /// <summary>
    /// Delivery method the server forwards <see cref="Payload"/> with — set to the inner packet's own
    /// method so the relay keeps its QoS end to end. Stored (not a constant) so it round-trips to the server.
    /// </summary>
    [ProtoMember(1)]
    public DeliveryMethod DeliveryMethod { get; }

    /// <summary>Instance the recipients belong to (the client-derived settlement+location id).</summary>
    [ProtoMember(2)]
    public string InstanceId { get; }

    /// <summary>The target controller on the way to the server, the source controller on the way back.</summary>
    [ProtoMember(3)]
    public string ControllerId { get; }

    /// <summary>The already-serialized inner packet, relayed verbatim.</summary>
    [ProtoMember(4)]
    public byte[] Payload { get; }

    /// <summary>
    /// Whether this is the server's entry barrier (see <see cref="EntryBarrier"/>), which carries no payload; derived, so
    /// it never goes on the wire. Null counts too, since an empty payload can arrive either way.
    /// </summary>
    public bool IsEntryBarrier => Payload == null || Payload.Length == 0;

    public RelayPacket(DeliveryMethod deliveryMethod, string instanceId, string controllerId, byte[] payload)
    {
        DeliveryMethod = deliveryMethod;
        InstanceId = instanceId;
        ControllerId = controllerId;
        Payload = payload;
    }

    /// <summary>
    /// The server sends this to a mission entrant on the relay channel ahead of any relayed traffic for that visit, so the
    /// client can tell an earlier visit's relays still in flight apart from this one's.
    /// </summary>
    public static RelayPacket EntryBarrier(string instanceId) =>
        new RelayPacket(DeliveryMethod.ReliableOrdered, instanceId, null, Array.Empty<byte>());
}
