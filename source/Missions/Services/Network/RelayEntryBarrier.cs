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
    private string acceptedInstanceId;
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
    public void Accept(int echoedGeneration, int currentGeneration, string instanceId)
    {
        if (echoedGeneration > currentGeneration)
        {
            logger.Warning("Ignored a relay entry barrier for generation {EchoedGeneration}, newer than this client's " +
                "{CurrentGeneration}; the entry generation echo is broken", echoedGeneration, currentGeneration);
            return;
        }

        if (echoedGeneration < currentGeneration)
        {
            logger.Debug("Ignored a relay entry barrier for generation {EchoedGeneration}; this client is at {CurrentGeneration}",
                echoedGeneration, currentGeneration);
            return;
        }

        acceptedGeneration = echoedGeneration;
        acceptedInstanceId = instanceId;
        FlushDrops();
    }

    public bool IsOtherInstance(int generation, string instanceId) =>
        acceptedGeneration == generation && acceptedInstanceId != instanceId;

    // Passes an ordered relay read at a generation whose barrier has arrived; otherwise it was forwarded before this entry,
    // so the drop is recorded and refused.
    public bool TryPass(int generation, string sender, string instanceId)
    {
        if (acceptedGeneration == generation) return true;

        RecordDrop(generation, sender, instanceId);
        return false;
    }

    // Logs and resets the drops counted after the current generation's first.
    public void FlushDrops()
    {
        if (droppedAfterFirst == 0) return;

        logger.Warning("Dropped {Count} more relay payload(s) forwarded before this client's entry", droppedAfterFirst);
        droppedAfterFirst = 0;
    }

    // Logs a generation's first drop and counts the rest, first flushing an earlier generation's count so each visit
    // reports its own.
    private void RecordDrop(int generation, string sender, string instanceId)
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
}
