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
    private readonly Func<DateTime> getUtcNow;

    // Relay and membership traffic both arrive on the network poller; the lock keeps Dispose safe beside it.
    private readonly object gate = new();
    // Per sender: reliable payloads that arrived before this client learned the sender joined.
    private readonly Dictionary<string, HeldPayloads> held = new();

    public PacketType PacketType => PacketType.Relay;

    // Resolved by Autofac with the real clock.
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
            () => DateTime.UtcNow)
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
        Func<DateTime> getUtcNow)
    {
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.messageBroker = messageBroker;
        this.missionContext = missionContext;
        this.serializer = serializer;
        this.battleBenchmark = battleBenchmark;
        this.getUtcNow = getUtcNow;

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

    // Dispatches a member's payload behind its released holds, or holds a non-member's reliable payload; the relay
    // channel is not ordered against the membership messages, so a sender's traffic can beat its announced entry.
    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        var relay = (RelayPacket)packet;
        string sender = relay.ControllerId;
        if (!missionContext.ControllersInMission.Contains(sender))
        {
            int generation = missionContext.Generation;
            lock (gate)
            {
                DateTime utcNow = getUtcNow();
                DropExpired(utcNow);
                if (relay.IsReliable)
                    Hold(sender, new HeldPayload(peer, relay.InstanceId, generation, relay.Payload, utcNow));
            }
            return;
        }

        // A sender that is a member again releases what it left held, so its order survives.
        ReleaseHeld(sender, relay.InstanceId);
        Dispatch(peer, relay.Payload);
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
        ReleaseHeld(payload.What.ControllerId, payload.What.InstanceId);
    }

    // Drops a sender's held payloads when it leaves. Its relays still in flight from before the leave can arrive after
    // this, and are released if it re-enters the same instance within HoldTimeout.
    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Drops a sender's held payloads when it disconnects, as for a graceful leave.
    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Dispatches the sender's unexpired held payloads for this visit, so an expired or earlier visit's hold never applies.
    private void ReleaseHeld(string sender, string instanceId)
    {
        HeldPayload[] released;
        lock (gate)
        {
            DropExpired(getUtcNow());
            released = TakeHeld(sender, instanceId);
        }

        foreach (var payload in released)
        {
            try
            {
                Dispatch(payload.Peer, payload.Data);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to process a held relay payload from {Sender}", sender);
            }
        }
    }

    // Removes a departed sender's held payloads, logging how many were dropped.
    private void DropDeparted(string sender)
    {
        lock (gate)
        {
            var departed = RemoveHeld(sender);
            if (departed == null) return;

            Logger.Warning(
                "Dropped {Count} held relay payload(s) and {Overflowed} past the {Max} cap from {Sender}: it left the mission",
                departed.Payloads.Count, departed.Overflowed, LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer, sender);
        }
    }

    // Removes the sender's held payloads, returning those for its current instance and this client's current visit.
    private HeldPayload[] TakeHeld(string sender, string instanceId)
    {
        var senderHeld = RemoveHeld(sender);
        if (senderHeld == null) return Array.Empty<HeldPayload>();

        int generation = missionContext.Generation;
        var released = senderHeld.Payloads
            .Where(payload => payload.InstanceId == instanceId && payload.Generation == generation)
            .ToArray();
        int stale = senderHeld.Payloads.Count - released.Length;
        if (stale > 0 || senderHeld.Overflowed > 0)
            Logger.Warning(
                "Dropped {Count} held relay payload(s) from {Sender} for an earlier visit or an instance other than " +
                "{InstanceId}, and {Overflowed} past the {Max} cap",
                stale, sender, instanceId, senderHeld.Overflowed, LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer);
        return released;
    }

    // Removes and returns the sender's held payloads, or null when none are held.
    private HeldPayloads RemoveHeld(string sender)
    {
        if (!held.TryGetValue(sender, out var senderHeld)) return null;

        held.Remove(sender);
        return senderHeld;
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
        if (held.Count == 0) return;

        foreach (var sender in held.Keys.ToArray())
        {
            var senderHeld = held[sender];
            var queue = senderHeld.Payloads;
            int dropped = 0;
            while (queue.Count > 0 && utcNow - queue.Peek().HeldSinceUtc >= HoldTimeout)
            {
                queue.Dequeue();
                dropped++;
            }

            if (dropped == 0) continue;

            if (queue.Count == 0) RemoveHeld(sender);
            // Reported here, so a sender still held does not report the same overflow again later.
            int overflowed = senderHeld.Overflowed;
            senderHeld.Overflowed = 0;
            Logger.Warning(
                "Dropped {Count} relay payload(s) and {Overflowed} past the {Max} cap from {Sender}: it was not a " +
                "mission member within {Seconds:0}s",
                dropped, overflowed, LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer, sender, HoldTimeout.TotalSeconds);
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
            Logger.Error("Relayed payload deserialized to neither IPacket nor IMessage: {Type}", received?.GetType());
    }

    // One sender's held payloads in arrival order, plus how many arrived past the cap and were dropped.
    private sealed class HeldPayloads
    {
        public readonly Queue<HeldPayload> Payloads = new();
        public int Overflowed;
    }

    // A relayed payload held until its sender joins, with the instance and local visit it arrived in and when.
    private readonly struct HeldPayload
    {
        public HeldPayload(NetPeer peer, string instanceId, int generation, byte[] data, DateTime heldSinceUtc)
        {
            Peer = peer;
            InstanceId = instanceId;
            Generation = generation;
            Data = data;
            HeldSinceUtc = heldSinceUtc;
        }

        public NetPeer Peer { get; }
        public string InstanceId { get; }
        public int Generation { get; }
        public byte[] Data { get; }
        public DateTime HeldSinceUtc { get; }
    }
}
