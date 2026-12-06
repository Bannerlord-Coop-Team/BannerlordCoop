using Serilog;

namespace Missions.Services.Network;

/// <summary>
/// Tracks the last server entry barrier this client accepted and accounts for the ordered relays dropped before it,
/// logging each visit's first drop and a count of the rest. Not thread-safe; its owner locks around it.
/// </summary>
internal class RelayEntryBarrier
{
    private readonly ILogger logger;
    // Mission generation of the last accepted barrier; no real generation matches before the first.
    private int acceptedGeneration = -1;
    // Generation whose drops are being counted; none before the first drop.
    private int droppingGeneration = -1;
    // Drops in that generation after its first, which was logged on its own.
    private int droppedAfterFirst;

    // Logs drops through its owner's logger.
    public RelayEntryBarrier(ILogger logger)
    {
        this.logger = logger;
    }

    // Accepts a barrier that echoes the current generation, letting this visit's ordered relays through; ignores any other.
    public void Accept(int echoedGeneration, int currentGeneration)
    {
        if (echoedGeneration != currentGeneration) return;

        acceptedGeneration = echoedGeneration;
        FlushDrops();
    }

    // Whether the barrier for the given generation's entry has arrived, so an ordered relay read at it belongs to that entry.
    public bool HasArrived(int generation) => acceptedGeneration == generation;

    // Logs a generation's first drop and counts the rest, first flushing an earlier generation's count so each visit
    // reports its own.
    public void RecordDrop(int generation, string sender, string instanceId)
    {
        if (droppingGeneration == generation)
        {
            droppedAfterFirst++;
            return;
        }

        FlushDrops();
        droppingGeneration = generation;
        logger.Warning(
            "Dropped a relay payload from {Sender} for {InstanceId}: it was forwarded before this client's current " +
            "entry; counting further drops until the next entry barrier",
            sender, instanceId);
    }

    // Logs and resets the drops counted after the current generation's first.
    public void FlushDrops()
    {
        if (droppedAfterFirst == 0) return;

        logger.Warning("Dropped {Count} more relay payload(s) forwarded before this client's entry", droppedAfterFirst);
        droppedAfterFirst = 0;
    }
}
