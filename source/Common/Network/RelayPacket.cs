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

    /// <summary>Entry barrier only: the entrant's mission generation echoed from its entry, so a late barrier is ignored.</summary>
    [ProtoMember(5)]
    public int Generation { get; }

    /// <summary>Server-issued membership of the sender on forwarded reliable ordered relays.</summary>
    [ProtoMember(6)]
    public Guid SourceCredential { get; }

    public bool MatchesCredential(Guid credential) => SourceCredential == Guid.Empty || SourceCredential == credential;

    /// <summary>
    /// Whether this is the server's entry barrier (see <see cref="EntryBarrier"/>), which carries no payload; derived, so
    /// it never goes on the wire. Null counts too, since an empty payload can arrive either way.
    /// </summary>
    public bool IsEntryBarrier => Payload == null || Payload.Length == 0;

    // Builds a payload relay, which carries no generation.
    public RelayPacket(DeliveryMethod deliveryMethod, string instanceId, string controllerId, byte[] payload)
        : this(deliveryMethod, instanceId, controllerId, payload, generation: 0)
    {
    }

    /// <summary>Only ordered relays need the sender's credential. Unreliable packets must still fit one datagram.</summary>
    public RelayPacket ForwardedBy(string controllerId, Guid peerCredential) =>
        new RelayPacket(DeliveryMethod, InstanceId, controllerId, Payload, 0, QueuesBehindEntryBarrier ? peerCredential : default);

    // Sets every field; only the entry barrier passes a generation.
    private RelayPacket(DeliveryMethod deliveryMethod, string instanceId, string controllerId, byte[] payload, int generation,
        Guid sourceCredential = default)
    {
        DeliveryMethod = deliveryMethod;
        InstanceId = instanceId;
        ControllerId = controllerId;
        Payload = payload;
        Generation = generation;
        SourceCredential = sourceCredential;
    }

    /// <summary>
    /// The server sends this to a mission entrant on the relay channel ahead of any relayed traffic for that visit, echoing
    /// the entry's <paramref name="generation"/>, so the client can tell an earlier visit's relays apart from this one's.
    /// </summary>
    public static RelayPacket EntryBarrier(string instanceId, int generation) =>
        new RelayPacket(DeliveryMethod.ReliableOrdered, instanceId, null, Array.Empty<byte>(), generation);

    /// <summary>
    /// Whether this relay arrives after an earlier <see cref="EntryBarrier"/>: the barrier is ReliableOrdered, and LiteNetLib
    /// orders packets only within one delivery method. Derived, so it never goes on the wire.
    /// </summary>
    public bool QueuesBehindEntryBarrier => DeliveryMethod == DeliveryMethod.ReliableOrdered;
}
