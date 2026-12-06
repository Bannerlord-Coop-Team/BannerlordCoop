using Common.BattleBenchmark;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Coop.Core.Common.Network;
using LiteNetLib;

namespace Coop.Core.Server.Services.Instances.Relay;

/// <summary>
/// Server-side relay fallback: forwards a <see cref="RelayPacket"/>'s payload to the live connection of the
/// controller it names, resolved per instance by the <see cref="IMissionManager"/>, on
/// <see cref="CoopNetworkBase.RelayChannel"/>. The payload is never deserialized here; it is re-wrapped in a
/// <see cref="RelayPacket"/> naming the source controller, so the receiver can hold it until that sender is a member.
/// </summary>
internal class RelayPacketHandler : IPacketHandler
{
    private readonly IPacketManager packetManager;
    private readonly IMissionManager missionManager;
    private readonly IBattleBenchmarkRecorder battleBenchmark;
    private readonly IRelayDropLog dropLog;
    private readonly ICommonSerializer serializer;

    public PacketType PacketType => PacketType.Relay;

    public RelayPacketHandler(
        IPacketManager packetManager,
        IMissionManager missionManager,
        IBattleBenchmarkRecorder battleBenchmark,
        IRelayDropLog dropLog,
        ICommonSerializer serializer)
    {
        this.packetManager = packetManager;
        this.missionManager = missionManager;
        this.battleBenchmark = battleBenchmark;
        this.dropLog = dropLog;
        this.serializer = serializer;

        packetManager.RegisterPacketHandler(this);
    }

    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
    }

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        RelayPacket relayPacket = (RelayPacket)packet;

        if (!missionManager.TryGetRelayTarget(
                peer, relayPacket.InstanceId, relayPacket.ControllerId, out var target, out var sourceControllerId))
        {
            dropLog.RecordDrop(peer, relayPacket.InstanceId, relayPacket.ControllerId);
            return;
        }

        byte[] forwarded = serializer.Serialize(new RelayPacket(
            relayPacket.DeliveryMethod,
            relayPacket.InstanceId,
            sourceControllerId,
            relayPacket.Payload));
        target.Send(forwarded, CoopNetworkBase.RelayChannel, relayPacket.DeliveryMethod);
        // The payload is never deserialized here, so the benchmark counts it as relay traffic.
        battleBenchmark.RecordTypeSent(typeof(RelayPacket), forwarded.Length);
    }
}
