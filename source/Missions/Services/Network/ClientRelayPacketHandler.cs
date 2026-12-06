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

    private static readonly ILogger Logger = LogManager.GetLogger<ClientRelayPacketHandler>();

    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IMessageBroker messageBroker;
    private readonly IMissionContext missionContext;
    private readonly ICommonSerializer serializer;
    private readonly IBattleBenchmarkRecorder battleBenchmark;

    // Relay and membership traffic both arrive on the network poller; the lock keeps Dispose safe beside it.
    private readonly object gate = new();
    // Per sender: reliable payloads that arrived before this client learned the sender joined.
    private readonly Dictionary<string, HeldPayloads> held = new();

    public PacketType PacketType => PacketType.Relay;

    // Registers for relay packets and for the membership events that release or drop a sender's held payloads.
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
        messageBroker.Subscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
    }

    // Unregisters every subscription and discards whatever is still held.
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
        }
    }

    // Handles a relay packet the server forwarded, timestamping any hold with the current time.
    public void HandlePacket(NetPeer peer, IPacket packet) => HandlePacket(peer, (RelayPacket)packet, DateTime.UtcNow);

    // Dispatches a member's payload behind its released holds, or holds a non-member's reliable payload; the relay
    // channel is not ordered against the membership messages, so a sender's traffic can beat its announced entry.
    internal void HandlePacket(NetPeer peer, RelayPacket relay, DateTime utcNow)
    {
        string sender = relay.ControllerId;
        if (!missionContext.ControllersInMission.Contains(sender))
        {
            bool reliable = relay.DeliveryMethod != DeliveryMethod.Unreliable &&
                            relay.DeliveryMethod != DeliveryMethod.Sequenced;
            lock (gate)
            {
                DropExpired(utcNow);
                if (reliable) Hold(sender, new HeldPayload(peer, relay.InstanceId, relay.Payload, utcNow));
            }
            return;
        }

        // A sender that is a member again releases what it left held, so its order survives.
        ReleaseHeld(sender, relay.InstanceId, utcNow);
        Dispatch(peer, relay.Payload);
    }

    // Dispatches the sender's unexpired held payloads for the instance it is in, so an expired hold is never applied.
    internal void ReleaseHeld(string sender, string instanceId, DateTime utcNow)
    {
        HeldPayload[] released;
        lock (gate)
        {
            DropExpired(utcNow);
            released = TakeHeld(sender, instanceId);
        }

        foreach (var payload in released)
            Dispatch(payload.Peer, payload.Data);
    }

    // Defers releasing an entering sender's held payloads to Handle_MissionPeerEnteredLast, which runs after every
    // other subscriber of the same publish.
    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        lock (gate)
        {
            if (!held.ContainsKey(payload.What.ControllerId)) return;
        }

        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
    }

    // A subscription added during a publish joins it, so this runs after every other subscriber applied the entry
    // (e.g. cleared the sender's withdrawal) and the released payloads queue behind that game-thread work.
    private void Handle_MissionPeerEnteredLast(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        ReleaseHeld(payload.What.ControllerId, payload.What.InstanceId, DateTime.UtcNow);
    }

    // Drops a sender's held payloads when it leaves, so a quick rejoin cannot release the visit that just ended.
    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Drops a sender's held payloads when it disconnects, as for a graceful leave.
    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Removes a departed sender's held payloads, logging how many were dropped.
    private void DropDeparted(string sender)
    {
        lock (gate)
        {
            var departed = RemoveHeld(sender);
            if (departed == null || departed.Count == 0) return;

            Logger.Warning("Dropped {Count} held relay payload(s) from {Sender}: it left the mission before they applied",
                departed.Count, sender);
        }
    }

    // Removes the sender's held payloads, returning those for the instance it is now in and dropping any older visit's.
    private HeldPayload[] TakeHeld(string sender, string instanceId)
    {
        var queue = RemoveHeld(sender);
        if (queue == null) return Array.Empty<HeldPayload>();

        var released = queue.Where(payload => payload.InstanceId == instanceId).ToArray();
        int stale = queue.Count - released.Length;
        if (stale > 0)
            Logger.Warning("Dropped {Count} held relay payload(s) from {Sender} for an instance other than {InstanceId}",
                stale, sender, instanceId);
        return released;
    }

    // Removes the sender's hold and returns its queue, logging once how many payloads overflowed the hold cap.
    private Queue<HeldPayload> RemoveHeld(string sender)
    {
        if (!held.TryGetValue(sender, out var senderHeld)) return null;

        held.Remove(sender);
        if (senderHeld.Overflowed > 0)
            Logger.Warning("Dropped {Count} relay payload(s) from {Sender}: {Max} were already held until it joined",
                senderHeld.Overflowed, sender, LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer);
        return senderHeld.Payloads;
    }

    // Queues a payload until its sender joins, counting instead of logging those past the direct mesh's cap.
    private void Hold(string sender, HeldPayload payload)
    {
        if (!held.TryGetValue(sender, out var senderHeld))
        {
            senderHeld = new HeldPayloads();
            held[sender] = senderHeld;
        }

        if (senderHeld.Payloads.Count >= LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer)
        {
            senderHeld.Overflowed++;
            return;
        }

        senderHeld.Payloads.Enqueue(payload);
    }

    // A sender that never joins, or left for good, would otherwise hold its traffic for the rest of the session.
    private void DropExpired(DateTime utcNow)
    {
        foreach (var sender in held.Keys.ToArray())
        {
            var queue = held[sender].Payloads;
            int dropped = 0;
            while (queue.Count > 0 && utcNow - queue.Peek().HeldSinceUtc >= HoldTimeout)
            {
                queue.Dequeue();
                dropped++;
            }

            if (queue.Count == 0) RemoveHeld(sender);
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

    // One sender's held payloads in arrival order, plus how many arrived past the cap and were dropped.
    private sealed class HeldPayloads
    {
        public readonly Queue<HeldPayload> Payloads = new();
        public int Overflowed;
    }

    // A relayed payload held until its sender joins, with the instance it was sent for and when it was held.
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
