using Common.Network;
using Common.PacketHandlers;
using Coop.Core.Common.Network;
using LiteNetLib;

namespace Coop.Core.Server.Services.Instances.Relay;

/// <summary>
/// Server-side relay fallback: forwards a <see cref="RelayPacket"/>'s payload to the live connection of the
/// controller it names, resolved per instance by the <see cref="IMissionManager"/>, on
/// <see cref="CoopNetworkBase.RelayChannel"/>. The payload is never deserialized here; it is re-wrapped in a
/// <see cref="RelayPacket"/> naming the source controller, so the receiver can hold it until that sender is a member.
/// </summary>
internal class ServerRelayPacketHandler : IPacketHandler
{
    private readonly IPacketManager packetManager;
    private readonly IMissionManager missionManager;
    private readonly IRelayDropLog dropLog;
    private readonly INetwork network;

    public PacketType PacketType => PacketType.Relay;

    // Registers for relay packets, which it forwards through the network and counts as dropped when they have no target.
    public ServerRelayPacketHandler(
        IPacketManager packetManager,
        IMissionManager missionManager,
        IRelayDropLog dropLog,
        INetwork network)
    {
        this.packetManager = packetManager;
        this.missionManager = missionManager;
        this.dropLog = dropLog;
        this.network = network;

        packetManager.RegisterPacketHandler(this);
    }

    // Stops receiving relay packets.
    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
    }

    // Forwards the payload to its target in an envelope naming the source, or counts it as dropped when there is none.
    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        RelayPacket relayPacket = (RelayPacket)packet;

        if (!missionManager.TryGetRelayTarget(
                peer, relayPacket.InstanceId, relayPacket.ControllerId, out var target, out var sourceControllerId))
        {
            dropLog.RecordDrop(peer, relayPacket.InstanceId, relayPacket.ControllerId);
            return;
        }

        // SendImmediate, because Send routes through the join queue; the network picks the relay channel itself.
        network.SendImmediate(target, new RelayPacket(
            relayPacket.DeliveryMethod, relayPacket.InstanceId, sourceControllerId, relayPacket.Payload));
    }
}
