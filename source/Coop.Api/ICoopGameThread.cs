using System;

namespace Coop.Api;

/// <summary>
/// Runs work on the game thread. Received messages arrive on the network thread, so a handler runs game code through
/// <see cref="RunSafe"/>.
/// </summary>
public interface ICoopGameThread
{
    /// <summary>
    /// Runs <paramref name="action"/> on the game thread: right away when the caller is already on it, such as in a patch,
    /// otherwise on a later frame. An exception it throws is logged, not rethrown.
    /// </summary>
    void RunSafe(Action action);
}
