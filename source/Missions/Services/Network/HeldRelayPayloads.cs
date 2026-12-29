using Common.Network;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;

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
    private int generation;

    // Logs drops through its owner's logger and stamps and expires payloads by the given clock.
    public HeldRelayPayloads(ILogger logger, Func<DateTime> getUtcNow)
    {
        this.logger = logger;
        this.getUtcNow = getUtcNow;
    }

    public bool IsConfirmed(RelayPacket relay, int generation) =>
        this.generation == generation && held.TryGetValue(relay.ControllerId, out var senderHold) &&
        senderHold.Confirmed is NetworkMissionPeerEntered entered && Matches(relay, entered);

    private SenderHold GetOrAddSender(string sender)
    {
        if (!held.TryGetValue(sender, out var senderHold))
            held[sender] = senderHold = new SenderHold();
        return senderHold;
    }

    // Queues a payload until its sender joins, after expiring old ones; counts instead of logging those past the cap.
    public void Hold(NetPeer peer, RelayPacket relay, int generation)
    {
        string sender = relay.ControllerId;
        DateTime utcNow = getUtcNow();
        DropExpired(utcNow, generation);

        var senderHold = GetOrAddSender(sender);
        if (senderHold.Payloads.Count >= LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer)
        {
            senderHold.Overflowed++;
            return;
        }

        senderHold.Payloads.Enqueue(new HeldPayload(peer, relay, utcNow));
    }

    // A surviving stream marker cannot release direct traffic if an earlier ordered relay from this visit expired.
    public HeldPayload[] Take(NetworkMissionPeerEntered entered, int generation, out bool incomplete)
    {
        string sender = entered.ControllerId;
        DropExpired(getUtcNow(), generation);

        // Remember the entry even when no relays are waiting. A replacement can send before its own entry.
        var senderHold = GetOrAddSender(sender);
        senderHold.Confirmed = entered;
        incomplete = senderHold.Expired.Remove((entered.InstanceId, entered.PeerCredential));
        if (senderHold.Payloads.Count == 0) return Array.Empty<HeldPayload>();

        // A reconnect rotates the credential without a departure. Keep its relays in order for its own announcement.
        var released = new List<HeldPayload>();
        var payloads = senderHold.Payloads;
        for (int remaining = payloads.Count; remaining > 0; remaining--)
        {
            var payload = payloads.Dequeue();
            if (!Matches(payload.Relay, entered))
                payloads.Enqueue(payload);
            else if (!incomplete)
                released.Add(payload);
        }

        if (payloads.Count == 0 && senderHold.Expired.Count == 0)
        {
            LogDropped(0, senderHold.Overflowed, sender, "the hold was full");
            senderHold.Overflowed = 0;
        }
        return released.ToArray();
    }

    private static bool Matches(RelayPacket relay, NetworkMissionPeerEntered entered) =>
        relay.InstanceId == entered.InstanceId &&
        (relay.SourceCredential == Guid.Empty || relay.SourceCredential == entered.PeerCredential);

    // Removes and logs everything held from the sender.
    public void DropSender(string sender, string reason)
    {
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
    }

    // The queue and its record of expired memberships both belong to one local visit.
    private void DropExpired(DateTime utcNow, int generation)
    {
        if (this.generation != generation)
        {
            DropAll("the local client left the mission");
            this.generation = generation;
            return;
        }

        var emptied = new List<string>();
        foreach (var entry in held)
        {
            var senderHold = entry.Value;
            int expired = DequeueExpired(senderHold, utcNow);
            if (expired == 0) continue;

            LogDropped(expired, senderHold.Overflowed, entry.Key,
                $"it was not a mission member within {HoldTimeout.TotalSeconds:0}s");
            // Reported now, so a sender still held does not report the same overflow again later.
            senderHold.Overflowed = 0;
            if (!senderHold.Confirmed.HasValue && senderHold.Payloads.Count == 0 && senderHold.Expired.Count == 0)
                emptied.Add(entry.Key);
        }

        foreach (var sender in emptied)
            held.Remove(sender);
    }

    // Dequeues the expired payloads from the front of an arrival-ordered queue, returning how many.
    private static int DequeueExpired(SenderHold senderHold, DateTime utcNow)
    {
        var payloads = senderHold.Payloads;
        int expired = 0;
        while (payloads.Count > 0 && IsExpired(payloads.Peek(), utcNow))
        {
            var relay = payloads.Dequeue().Relay;
            if (relay.SourceCredential != Guid.Empty)
                senderHold.Expired.Add((relay.InstanceId, relay.SourceCredential));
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
        public readonly HashSet<(string InstanceId, Guid Credential)> Expired = new();
        public NetworkMissionPeerEntered? Confirmed;
        public int Overflowed;
    }

    // A relayed payload held until its sender joins.
    internal readonly struct HeldPayload
    {
        public HeldPayload(NetPeer peer, RelayPacket relay, DateTime heldSinceUtc)
        {
            Peer = peer;
            Relay = relay;
            HeldSinceUtc = heldSinceUtc;
        }

        public NetPeer Peer { get; }
        public RelayPacket Relay { get; }
        public DateTime HeldSinceUtc { get; }
    }
}
