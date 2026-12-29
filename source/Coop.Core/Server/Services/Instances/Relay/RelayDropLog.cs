using Common.Logging;
using Common.Util;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;

namespace Coop.Core.Server.Services.Instances.Relay;

/// <summary>
/// Counts relay packets the server drops for having no target, so a burst of stale relays after a leave
/// logs one summary line per source, instance and controller every few seconds instead of one per packet.
/// </summary>
public interface IRelayDropLog : IDisposable
{
    /// <summary>
    /// Counts one relay packet from <paramref name="sourcePeer"/> that could not be forwarded.
    /// </summary>
    void RecordDrop(NetPeer sourcePeer, string instanceId, string controllerId);
}

/// <inheritdoc cref="IRelayDropLog"/>
internal class RelayDropLog : IRelayDropLog
{
    internal static readonly TimeSpan SummaryInterval = TimeSpan.FromSeconds(5);

    private readonly ILogger logger;
    private readonly Poller poller;
    // The network Poller records drops while this class's own poller and Dispose log them.
    private readonly object gate = new object();
    private Dictionary<(NetPeer Source, string InstanceId, string ControllerId), int> drops = new();

    // Production constructor: starts the poller so summaries log on their own every SummaryInterval.
    public RelayDropLog() : this(LogManager.GetLogger<RelayDropLog>())
    {
        poller.Start();
    }

    // Test constructor: leaves the poller stopped so tests drive LogSummary directly.
    internal RelayDropLog(ILogger logger)
    {
        this.logger = logger;
        poller = new Poller(_ => LogSummary(), SummaryInterval);
    }

    // Adds one drop to the count for its source, instance and controller until the next summary.
    public void RecordDrop(NetPeer sourcePeer, string instanceId, string controllerId)
    {
        var key = (sourcePeer, instanceId, controllerId);
        lock (gate)
        {
            drops.TryGetValue(key, out int count);
            drops[key] = count + 1;
        }
    }

    // Logs and clears the counts gathered since the last summary; the lock lets a last tick overlap Dispose.
    internal void LogSummary()
    {
        Dictionary<(NetPeer Source, string InstanceId, string ControllerId), int> summary;
        lock (gate)
        {
            if (drops.Count == 0) return;

            summary = drops;
            drops = new();
        }

        foreach (var entry in summary)
        {
            var source = entry.Key.Source;
            logger.Warning(
                "Dropped {Count} relay packet(s) from peer {PeerId}@{Endpoint} with no target for instance ({InstanceId}) controller ({ControllerId})",
                entry.Value,
                source.Id,
                source.Address,
                entry.Key.InstanceId,
                entry.Key.ControllerId);
        }
    }

    // Stops the summary poller and logs whatever was counted since its last tick.
    public void Dispose()
    {
        poller.Stop();
        LogSummary();
    }
}
