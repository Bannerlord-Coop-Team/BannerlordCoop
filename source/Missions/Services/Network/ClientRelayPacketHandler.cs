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
using System.Collections.Generic;
using System.Linq;

namespace Missions.Services.Network;

/// <summary>
/// Client side of the relay fallback: dispatches a payload the server forwarded from another mission member, holding a
/// reliable one until this client learned its sender joined, as the direct mesh holds an unannounced peer's traffic.
/// </summary>
public class ClientRelayPacketHandler : IPacketHandler
{
    internal static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(60);
    internal const int MaxHeldPayloadsPerSender = 4096;

    private static readonly ILogger Logger = LogManager.GetLogger<ClientRelayPacketHandler>();

    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IMessageBroker messageBroker;
    private readonly IMissionContext missionContext;
    private readonly ICommonSerializer serializer;
    private readonly IBattleBenchmarkRecorder battleBenchmark;

    // Relay and membership traffic both arrive on the network poller; the lock keeps Dispose safe beside it.
    private readonly object gate = new();
    // Per sender, in arrival order: reliable payloads that arrived before this client learned the sender joined.
    private readonly Dictionary<string, Queue<HeldPayload>> held = new();

    public PacketType PacketType => PacketType.Relay;

    public ClientRelayPacketHandler(
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IMessageBroker messageBroker,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark)
    {
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.messageBroker = messageBroker;
        this.missionContext = missionContext;
        this.serializer = serializer;
        this.battleBenchmark = battleBenchmark;

        packetManager.RegisterPacketHandler(this);
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
    }

    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        lock (gate)
        {
            held.Clear();
        }
    }

    public void HandlePacket(NetPeer peer, IPacket packet) => HandlePacket(peer, (RelayPacket)packet, DateTime.UtcNow);

    // The relay channel is not ordered against the membership messages, so a sender's traffic can beat its announced entry.
    internal void HandlePacket(NetPeer peer, RelayPacket relay, DateTime utcNow)
    {
        string sender = relay.ControllerId;
        bool isMember = missionContext.ControllersInMission.Contains(sender);
        bool reliable = relay.DeliveryMethod != DeliveryMethod.Unreliable &&
                        relay.DeliveryMethod != DeliveryMethod.Sequenced;
        HeldPayload[] released;
        lock (gate)
        {
            DropExpired(utcNow);

            if (!isMember)
            {
                if (reliable) Hold(sender, new HeldPayload(peer, relay.InstanceId, relay.Payload, utcNow));
                return;
            }

            // A sender that is a member again releases what it left held, so its order survives.
            released = TakeHeld(sender, relay.InstanceId);
        }

        foreach (var payload in released)
            Dispatch(payload.Peer, payload.Data);
        Dispatch(peer, relay.Payload);
    }

    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        lock (gate)
        {
            if (!held.ContainsKey(payload.What.ControllerId)) return;
        }

        // A subscription added during a publish joins it, so this runs after every other subscriber applied the
        // entry (e.g. cleared the sender's withdrawal) and the released payloads queue behind that game-thread work.
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
    }

    private void Handle_MissionPeerEnteredLast(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);

        HeldPayload[] released;
        lock (gate)
        {
            released = TakeHeld(payload.What.ControllerId, payload.What.InstanceId);
        }

        foreach (var heldPayload in released)
            Dispatch(heldPayload.Peer, heldPayload.Data);
    }

    // Removes the sender's held payloads, returning those for the instance it is now in and dropping any older visit's.
    private HeldPayload[] TakeHeld(string sender, string instanceId)
    {
        if (!held.TryGetValue(sender, out var queue)) return Array.Empty<HeldPayload>();

        held.Remove(sender);
        var released = queue.Where(payload => payload.InstanceId == instanceId).ToArray();
        int stale = queue.Count - released.Length;
        if (stale > 0)
            Logger.Warning("Dropped {Count} held relay payload(s) from {Sender} for an instance other than {InstanceId}",
                stale, sender, instanceId);
        return released;
    }

    private void Hold(string sender, HeldPayload payload)
    {
        if (!held.TryGetValue(sender, out var queue))
        {
            queue = new Queue<HeldPayload>();
            held[sender] = queue;
        }

        if (queue.Count >= MaxHeldPayloadsPerSender)
        {
            Logger.Warning("Dropped a relay payload from {Sender}: {Count} are already held until it joins",
                sender, queue.Count);
            return;
        }

        queue.Enqueue(payload);
    }

    // A sender that never joins, or left for good, would otherwise hold its traffic for the rest of the session.
    private void DropExpired(DateTime utcNow)
    {
        foreach (var sender in held.Keys.ToArray())
        {
            var queue = held[sender];
            int dropped = 0;
            while (queue.Count > 0 && utcNow - queue.Peek().HeldSinceUtc >= HoldTimeout)
            {
                queue.Dequeue();
                dropped++;
            }

            if (queue.Count == 0) held.Remove(sender);
            if (dropped > 0)
                Logger.Warning("Dropped {Count} relay payload(s) from {Sender}: it was not a mission member within {Seconds:0}s",
                    dropped, sender, HoldTimeout.TotalSeconds);
        }
    }

    // Dispatches the forwarded payload exactly as if it had arrived on its own from the server.
    private void Dispatch(NetPeer peer, byte[] payload)
    {
        try
        {
            object received = serializer.Deserialize(payload);
            battleBenchmark.RecordPayloadReceived(received, payload.Length);

            if (received is IPacket packet)
                packetManager.HandleReceive(peer, packet);
            else if (received is IMessage message)
                messagePacketHandler.PublishEvent(peer, message);
            else
                Logger.Error("Relayed payload deserialized to neither IPacket nor IMessage: {Type}", received?.GetType());
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to process relayed payload");
        }
    }

    private readonly struct HeldPayload
    {
        public HeldPayload(NetPeer peer, string instanceId, byte[] data, DateTime heldSinceUtc)
        {
            Peer = peer;
            InstanceId = instanceId;
            Data = data;
            HeldSinceUtc = heldSinceUtc;
        }

        public NetPeer Peer { get; }
        public string InstanceId { get; }
        public byte[] Data { get; }
        public DateTime HeldSinceUtc { get; }
    }
}
