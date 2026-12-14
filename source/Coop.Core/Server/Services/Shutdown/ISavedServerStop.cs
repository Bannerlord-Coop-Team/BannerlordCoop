using System;

namespace Coop.Core.Server.Services.Shutdown;

/// <summary>The optional host that can save the campaign and co-op session before exiting.</summary>
public interface ISavedServerStop
{
    /// <summary>Whether the campaign is running and the host has yet to start stopping.</summary>
    bool IsServing { get; }

    /// <summary>
    /// Reserves a saved exit on the game thread. An accepted request calls <paramref name="completed"/>
    /// once on the game thread.
    /// </summary>
    /// <param name="completed">
    /// Receives true after both the campaign save and session JSON are written and before the host exits.
    /// Receives false when the save fails and the host keeps serving.
    /// </param>
    bool TryRequestSavedExit(Action<bool> completed);
}
