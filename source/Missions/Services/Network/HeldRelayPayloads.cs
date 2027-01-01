using Common.Network;
using LiteNetLib;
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

    public bool IsHolding(string sender) => held.ContainsKey(sender);

    // Queues a payload until its sender joins, after expiring old ones; counts instead of logging those past the cap.
    public void Hold(NetPeer peer, RelayPacket relay, int generation)
    {
        string sender = relay.ControllerId;
        DateTime utcNow = getUtcNow();
        DropExpired(utcNow, generation);

        if (!held.TryGetValue(sender, out var senderHold))
            held[sender] = senderHold = new SenderHold();

        if (senderHold.Payloads.Count >= LiteNetP2PClient.MaxPendingReliablePayloadsPerPeer)
        {
            senderHold.MarkLost(relay);
            senderHold.Overflowed++;
            return;
        }

        senderHold.Payloads.Enqueue(new HeldPayload(peer, relay, utcNow));
    }

    // A surviving marker cannot release direct updates if an earlier ordered relay expired or exceeded the cap.
    public HeldPayload[] Take(string sender, string instanceId, Guid credential, int generation, out bool incomplete)
    {
        incomplete = false;
        DropExpired(getUtcNow(), generation);
        if (!held.TryGetValue(sender, out var senderHold)) return Array.Empty<HeldPayload>();
        incomplete = senderHold.Incomplete.Remove((instanceId, credential));

        // A reconnect rotates the credential without a departure. Keep its relays in order for its own announcement.
        var matching = new List<HeldPayload>();
        var kept = new Queue<HeldPayload>();
        foreach (var payload in senderHold.Payloads)
        {
            bool fromThisVisit = payload.Relay.InstanceId == instanceId && payload.Relay.MatchesCredential(credential);
            if (fromThisVisit)
                matching.Add(payload);
            else
                kept.Enqueue(payload);
        }

        senderHold.Payloads = kept;
        if (kept.Count == 0 && senderHold.Incomplete.Count == 0)
        {
            held.Remove(sender);
            LogDropped(0, senderHold.Overflowed, sender, "the hold was full");
        }
        return incomplete ? Array.Empty<HeldPayload>() : matching.ToArray();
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
            if (senderHold.Payloads.Count == 0 && senderHold.Incomplete.Count == 0)
                emptied.Add(entry.Key);
        }

        foreach (var sender in emptied)
            held.Remove(sender);
    }

    // Expired ordered relays mark their visit incomplete even if a later marker survives.
    private static int DequeueExpired(SenderHold senderHold, DateTime utcNow)
    {
        var payloads = senderHold.Payloads;
        int expired = 0;
        while (payloads.Count > 0 && IsExpired(payloads.Peek(), utcNow))
        {
            senderHold.MarkLost(payloads.Dequeue().Relay);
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
        public Queue<HeldPayload> Payloads = new();
        public readonly HashSet<(string InstanceId, Guid Credential)> Incomplete = new();
        public int Overflowed;

        public void MarkLost(RelayPacket relay)
        {
            // Only ordered relays carry a visit credential.
            if (relay.SourceCredential != Guid.Empty)
                Incomplete.Add((relay.InstanceId, relay.SourceCredential));
        }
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
