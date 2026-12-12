using System;

namespace Coop.Api;

/// <summary>
/// Runs work on the game thread. Received messages arrive on the network thread, so a handler runs game code through
/// <see cref="RunSafe"/>.
/// </summary>
public interface ICoopGameThread
{
    /// <summary>
    /// Queues <paramref name="action"/> to run on the game thread on a later frame. An exception it throws is logged,
    /// not rethrown.
    /// </summary>
    void RunSafe(Action action);
}
