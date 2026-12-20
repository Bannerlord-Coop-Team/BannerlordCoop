using LiteNetLib;
using Missions.Messages;
using System;
using System.Diagnostics;
using System.Threading;

namespace Missions.Services.Network;

/// <summary>Counts the ordered payloads published from one promoted connection, including after it disconnects.</summary>
internal sealed class ReceivedDirectStream
{
    public readonly NetPeer Peer;
    public readonly string ControllerId;
    public readonly Guid Id;
    // Deadline for the relay to provide this stream's marker.
    public readonly long RelayDeadline;
    public bool RelayMarkerReceived;
    public bool Closed { get; private set; }
    private long published;
    private readonly object publishedGate = new();
    public long Published => Interlocked.Read(ref published);

    public ReceivedDirectStream(NetPeer peer, string controllerId, Guid id, long relayDeadline)
    {
        Peer = peer;
        ControllerId = controllerId;
        Id = id;
        RelayDeadline = relayDeadline;
    }

    public void Close()
    {
        lock (publishedGate)
        {
            Closed = true;
            Monitor.PulseAll(publishedGate);
        }
    }

    public void MarkPublished()
    {
        Interlocked.Increment(ref published);
        lock (publishedGate) Monitor.PulseAll(publishedGate);
    }

    public void WaitForPublished(long expected, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        lock (publishedGate)
        {
            while (Published < expected && !Closed)
            {
                TimeSpan remaining = timeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero) return;
                Monitor.Wait(publishedGate, remaining);
            }
        }
    }
    public static DirectStreamResult EvaluateDirectStream(
        NetworkMissionDirectStreamEnded ended,
        ReceivedDirectStream direct,
        bool relayMarkerWithoutStream)
    {
        if (direct != null && direct.RelayMarkerReceived &&
            direct.Published == ended.PayloadCount)
            return DirectStreamResult.Complete;

        if (ended.PayloadCount == 0 && relayMarkerWithoutStream)
            return DirectStreamResult.NothingSent;

        return DirectStreamResult.Incomplete;
    }
}

internal enum DirectStreamResult
{
    Complete,
    NothingSent,
    Incomplete,
}
