using System;

namespace Coop.Core.Server.Services.Shutdown;

/// <summary>The optional host that can save the campaign and co-op session before exiting.</summary>
public interface ISavedServerStop
{
    bool IsServing { get; }

    /// <summary>
    /// Reserves a saved exit on the game thread. An accepted request calls <paramref name="completed"/>
    /// on the game thread after commitment and before exit, or after a failure has left the host serving.
    /// </summary>
    bool TryRequestSavedExit(Action<bool> completed);
}
