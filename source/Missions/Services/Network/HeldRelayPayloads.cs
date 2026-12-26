using Common.Network;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Services.Network;

/// <summary>
/// Per-sender store of reliable relayed payloads held until the sender is a mission member, capped at the mesh's per-peer
/// <see cref="LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer"/> and expired after <see cref="HoldTimeout"/>. Not
/// thread-safe; its owner locks around it.
/// </summary>
internal class HeldRelayPayloads
{
    internal static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(60);

    private readonly ILogger logger;
    private readonly Func<DateTime> getUtcNow;
    private readonly Dictionary<string, SenderHold> held = new();
    // An ordered relay can expire even before its marker reaches the hold. Remember the gap for this visit.
    private readonly Dictionary<string, (string InstanceId, int Generation)> expiredOrdered = new();

    // Logs drops through its owner's logger and stamps and expires payloads by the given clock.
    public HeldRelayPayloads(ILogger logger, Func<DateTime> getUtcNow)
    {
        this.logger = logger;
        this.getUtcNow = getUtcNow;
    }

    // Whether any payload from the sender is held.
    public bool IsHolding(string sender) => held.ContainsKey(sender);

    public bool HasExpiredPrefix(string sender, string instanceId, int generation) =>
        expiredOrdered.TryGetValue(sender, out var visit) && visit == (instanceId, generation);

    // Queues a payload until its sender joins, after expiring old ones; counts instead of logging those past the cap.
    public void Hold(NetPeer peer, RelayPacket relay, int generation)
    {
        string sender = relay.ControllerId;
        DateTime utcNow = getUtcNow();
        DropExpired(utcNow);

        if (!held.TryGetValue(sender, out var senderHold))
        {
            senderHold = new SenderHold();
            held[sender] = senderHold;
        }

        if (senderHold.Payloads.Count >= LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer)
        {
            senderHold.Overflowed++;
            return;
        }

        senderHold.Payloads.Enqueue(new HeldPayload(peer, relay, generation, utcNow));
    }

    // Removes the sender's payloads, returning its unexpired ones for its instance and this client's visit and dropping
    // the rest.
    public HeldPayload[] Take(string sender, string instanceId, int generation)
    {
        DropExpired(getUtcNow());
        if (!held.TryGetValue(sender, out var senderHold)) return Array.Empty<HeldPayload>();

        held.Remove(sender);
        var released = senderHold.Payloads
            .Where(payload => payload.Relay.InstanceId == instanceId && payload.Generation == generation)
            .ToArray();
        LogDropped(senderHold.Payloads.Count - released.Length, senderHold.Overflowed, sender,
            "they were for an earlier visit or an instance other than " + instanceId);
        return released;
    }

    // Removes and logs everything held from the sender.
    public void DropSender(string sender, string reason)
    {
        expiredOrdered.Remove(sender);
        if (!held.TryGetValue(sender, out var senderHold)) return;

        held.Remove(sender);
        LogDropped(senderHold.Payloads.Count, senderHold.Overflowed, sender, reason);
    }

    // Removes and logs everything held, with why it was dropped.
    public void DropAll(string reason)
    {
        foreach (var entry in held)
            LogDropped(entry.Value.Payloads.Count, entry.Value.Overflowed, entry.Key, reason);

        held.Clear();
        expiredOrdered.Clear();
    }

    // Drops and logs payloads held for HoldTimeout or longer, so a sender that never joins or left for good frees its hold.
    private void DropExpired(DateTime utcNow)
    {
        var emptied = new List<string>();
        foreach (var entry in held)
        {
            var senderHold = entry.Value;
            int expired = DequeueExpired(senderHold.Payloads, utcNow);
            if (expired == 0) continue;

            LogDropped(expired, senderHold.Overflowed, entry.Key,
                $"it was not a mission member within {HoldTimeout.TotalSeconds:0}s");
            // Reported now, so a sender still held does not report the same overflow again later.
            senderHold.Overflowed = 0;
            if (senderHold.Payloads.Count == 0)
                emptied.Add(entry.Key);
        }

        foreach (var sender in emptied)
            held.Remove(sender);
    }

    // Dequeues the expired payloads from the front of an arrival-ordered queue, returning how many.
    private int DequeueExpired(Queue<HeldPayload> payloads, DateTime utcNow)
    {
        int expired = 0;
        while (payloads.Count > 0 && IsExpired(payloads.Peek(), utcNow))
        {
            var payload = payloads.Dequeue();
            if (payload.Relay.DeliveryMethod == DeliveryMethod.ReliableOrdered)
                expiredOrdered[payload.Relay.ControllerId] = (payload.Relay.InstanceId, payload.Generation);
            expired++;
        }
        return expired;
    }

    // Whether the payload has been held for HoldTimeout or longer.
    private static bool IsExpired(HeldPayload payload, DateTime utcNow) => utcNow - payload.HeldSinceUtc >= HoldTimeout;

    // Logs one line for a sender's dropped payloads, including those past the cap; nothing when none were dropped.
    private void LogDropped(int count, int overflowed, string sender, string reason)
    {
        if (count == 0 && overflowed == 0) return;

        logger.Warning("Dropped {Count} held relay payload(s) and {Overflowed} past the {Max} cap from {Sender}: {Reason}",
            count, overflowed, LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer, sender, reason);
    }

    // One sender's held payloads in arrival order, plus how many arrived past the cap and were dropped.
    private sealed class SenderHold
    {
        public readonly Queue<HeldPayload> Payloads = new();
        public int Overflowed;
    }

    // A relayed payload held until its sender joins, with the instance and local visit it arrived in and when.
    internal readonly struct HeldPayload
    {
        // Records the payload with the instance and local visit it arrived in and when it was held.
        public HeldPayload(NetPeer peer, RelayPacket relay, int generation, DateTime heldSinceUtc)
        {
            Peer = peer;
            Relay = relay;
            Generation = generation;
            HeldSinceUtc = heldSinceUtc;
        }

        public NetPeer Peer { get; }
        public RelayPacket Relay { get; }
        public int Generation { get; }
        public DateTime HeldSinceUtc { get; }
    }
}
