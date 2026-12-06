using Common.BattleBenchmark;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;
using System.Linq;

namespace Missions.Services.Network;

/// <summary>
/// Client side of the relay fallback: dispatches a payload the server forwarded from another mission member, holding a
/// reliable one until this client learned its sender joined, as the direct mesh holds an unannounced peer's traffic.
/// </summary>
public class ClientRelayPacketHandler : IPacketHandler
{
    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IMessageBroker messageBroker;
    private readonly IMissionContext missionContext;
    private readonly ICommonSerializer serializer;
    private readonly IBattleBenchmarkRecorder battleBenchmark;
    private readonly ILogger logger;

    // Relay and membership traffic both arrive on the network poller; the lock keeps Dispose safe beside it.
    private readonly object gate = new();
    private readonly HeldRelayPayloads held;
    // Mission generation of the last accepted entry barrier; no real generation matches before the first.
    private int barrierGeneration = -1;
    // Generation whose first pre-barrier drop was logged on its own; none before the first drop.
    private int firstDropLoggedGeneration = -1;
    // Pre-barrier drops counted after that first one, logged at the next barrier or on Dispose.
    private int droppedBeforeBarrier;

    public PacketType PacketType => PacketType.Relay;

    // Resolved by Autofac with the real clock and logger.
    public ClientRelayPacketHandler(
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IMessageBroker messageBroker,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark)
        : this(
            packetManager,
            messagePacketHandler,
            messageBroker,
            missionContext,
            serializer,
            battleBenchmark,
            () => DateTime.UtcNow,
            LogManager.GetLogger<ClientRelayPacketHandler>())
    {
    }

    // Registers for relay packets and for the membership events that release or drop a sender's held payloads.
    internal ClientRelayPacketHandler(
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IMessageBroker messageBroker,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark,
        Func<DateTime> getUtcNow,
        ILogger logger)
    {
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.messageBroker = messageBroker;
        this.missionContext = missionContext;
        this.serializer = serializer;
        this.battleBenchmark = battleBenchmark;
        this.logger = logger;
        held = new HeldRelayPayloads(logger, getUtcNow);

        packetManager.RegisterPacketHandler(this);
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Subscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
    }

    // Unregisters every subscription, discards whatever is still held and logs any uncounted pre-barrier drops.
    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
        lock (gate)
        {
            held.Clear();
            LogDroppedBeforeBarrier();
        }
    }

    // Dispatches a member's payload or holds a non-member's reliable one; the relay channel is not ordered against the
    // membership messages, so a sender's traffic can beat its announced entry.
    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        var relay = (RelayPacket)packet;
        if (relay.IsEntryBarrier)
        {
            AcceptEntryBarrier(relay.Generation);
            return;
        }

        bool reliable = relay.DeliveryMethod.IsReliable();
        int generation;
        lock (gate)
        {
            // Read once, so a local leave after this check cannot stamp an earlier entry's relay with the new generation.
            generation = missionContext.Generation;
            // Only reliable relays queue behind the ReliableOrdered barrier; a stale unreliable one is harmless movement.
            if (reliable && barrierGeneration != generation)
            {
                RecordDropBeforeEntry(generation, relay);
                return;
            }
        }

        if (missionContext.ControllersInMission.Contains(relay.ControllerId))
        {
            Dispatch(peer, relay.Payload);
            return;
        }

        // A non-member's unreliable traffic is dropped, as on the mesh.
        if (!reliable) return;

        // Held, stamped with the generation read for it, until the sender's entry applies.
        lock (gate)
        {
            held.Hold(relay.ControllerId, peer, relay.InstanceId, generation, relay.Payload);
        }
    }

    // The server sends the barrier ReliableOrdered on the relay channel, so reliable relays after it belong to the entry
    // whose generation it echoes; a barrier for an earlier visit arrives after this client left it and is ignored.
    private void AcceptEntryBarrier(int entryGeneration)
    {
        lock (gate)
        {
            if (entryGeneration != missionContext.Generation) return;

            barrierGeneration = entryGeneration;
            LogDroppedBeforeBarrier();
        }
    }

    // Logs the first relay dropped for being forwarded before this client's current entry, per generation, and counts the
    // rest. The caller holds the gate.
    private void RecordDropBeforeEntry(int generation, RelayPacket relay)
    {
        if (firstDropLoggedGeneration == generation)
        {
            droppedBeforeBarrier++;
            return;
        }

        firstDropLoggedGeneration = generation;
        logger.Warning(
            "Dropped a relay payload from {Sender} for {InstanceId}: it was forwarded before this client's current " +
            "entry; counting further drops until the next entry barrier",
            relay.ControllerId, relay.InstanceId);
    }

    // Logs and resets the pre-barrier drops counted after the first one was logged. The caller holds the gate.
    private void LogDroppedBeforeBarrier()
    {
        if (droppedBeforeBarrier == 0) return;

        logger.Warning("Dropped {Count} more relay payload(s) forwarded before this client's current entry",
            droppedBeforeBarrier);
        droppedBeforeBarrier = 0;
    }

    // Defers releasing an entering sender's held payloads to Handle_MissionPeerEnteredLast, which runs after every
    // other subscriber of the same publish.
    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        lock (gate)
        {
            if (!held.IsHolding(payload.What.ControllerId)) return;
        }

        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
    }

    // Relies on the production MessageBroker handing a subscription added during a publish that same publish, so this
    // runs after every other subscriber applied the entry (e.g. cleared the sender's withdrawal) and the released
    // payloads queue behind that game-thread work.
    private void Handle_MissionPeerEnteredLast(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        ReleaseHeld(payload.What.ControllerId, payload.What.InstanceId);
    }

    // Drops a sender's held payloads when it leaves. Its relays still in flight from before the leave can arrive after
    // this, and are released if it re-enters the same instance within HoldTimeout.
    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload) =>
        DropDeparted(payload.What.ControllerId, "it left the mission");

    // Drops a sender's held payloads when it disconnects, as for a graceful leave.
    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        DropDeparted(payload.What.ControllerId, "it disconnected");

    // Removes and logs a departed sender's held payloads, with why it departed.
    private void DropDeparted(string sender, string reason)
    {
        lock (gate)
        {
            held.DropSender(sender, reason);
        }
    }

    // Dispatches the sender's unexpired held payloads for this visit, so an expired or earlier visit's hold never applies.
    private void ReleaseHeld(string sender, string instanceId)
    {
        HeldRelayPayloads.HeldPayload[] released;
        lock (gate)
        {
            released = held.Take(sender, instanceId, missionContext.Generation);
        }

        foreach (var payload in released)
        {
            try
            {
                Dispatch(payload.Peer, payload.Data);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to process a held relay payload from {Sender}", sender);
            }
        }
    }

    // Dispatches the forwarded payload exactly as if it had arrived on its own from the server.
    private void Dispatch(NetPeer peer, byte[] payload)
    {
        object received = serializer.Deserialize(payload);
        battleBenchmark.RecordPayloadReceived(received, payload.Length);

        if (received is IPacket packet)
            packetManager.HandleReceive(peer, packet);
        else if (received is IMessage message)
            messagePacketHandler.PublishEvent(peer, message);
        else
            logger.Error("Relayed payload deserialized to neither IPacket nor IMessage: {Type}", received?.GetType());
    }
}
