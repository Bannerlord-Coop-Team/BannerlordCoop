using Common.Messaging;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using LiteNetLib;
using Missions;

namespace BattleLab;

/// <summary>Use production envelopes and dispatch, even when the fixture supplies the underlying link.</summary>
internal sealed class CoopNetwork : IBattleNetwork
{
    private readonly BattleTransport transport;
    private readonly ICommonSerializer serializer;
    private readonly IReadOnlyCollection<string> remotes;

    public PacketManager Packets { get; } = new();
    public float Time { get; set; }
    public event Action<string, IMessage> Sending;
    public event Action<IPacket> Receiving;

    public CoopNetwork(BattleTransport transport, IMessageBroker broker, IReadOnlyCollection<string> remotes)
    {
        this.transport = transport;
        this.remotes = remotes;
        serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        _ = new MessagePacketHandler(broker, Packets, serializer);
        if (transport != null) transport.Received += Receive;
    }

    private void Receive(NetPeer sender, byte[] bytes)
    {
        if (serializer.Deserialize(bytes) is not IPacket packet)
            throw new InvalidDataException("Unknown co-op packet type");
        Receiving?.Invoke(packet);
        Packets.HandleReceive(sender, packet);
    }

    public void Send(string controllerId, IPacket packet, byte[] bytes)
    {
        if (transport != null && controllerId != "" && !remotes.Contains(controllerId))
            throw new InvalidDataException($"Unknown destination {controllerId}");
        transport?.Send(controllerId, bytes, packet.DeliveryMethod, Time);
    }

    public void Send(string controllerId, IPacket packet) => Send(controllerId, packet, serializer.Serialize(packet));
    public void SendAll(IPacket packet, byte[] bytes) => Send("", packet, bytes);
    public void SendAll(IPacket packet) => Send("", packet);

    public void Send(string controllerId, IMessage message)
    {
        Sending?.Invoke(controllerId, message);
        Send(controllerId, MessagePacket.Create(message, serializer));
    }

    public void SendAll(IMessage message) => Send("", message);

    public void SendAllBut(string excluded, IMessage message)
    {
        foreach (string id in remotes)
            if (id != excluded) Send(id, message);
    }

    public void SendAllBut(string excluded, IPacket packet)
    {
        foreach (string id in remotes)
            if (id != excluded) Send(id, packet);
    }

    // The disposable native mission owns connectivity. No campaign discovery or route metrics.
    public void ConnectToInstance(string instanceId) => throw new NotSupportedException();
    public void Start() => throw new NotSupportedException();
    public void Stop() => throw new NotSupportedException();
    public int GetMaxUnreliablePayloadBytes() => throw new NotSupportedException();
    public int GetMaxUnreliablePayloadBytes(string controllerId) => throw new NotSupportedException();
    public bool TryGetRouteHealth(string controllerId, out RouteHealth health)
    {
        health = default;
        return false;
    }
}
