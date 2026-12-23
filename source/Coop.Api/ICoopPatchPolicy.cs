using System;

namespace Coop.Api;

/// <summary>Decides whether vanilla code runs on this side, for an addon's Harmony prefixes.</summary>
public interface ICoopPatchPolicy
{
    /// <summary>
    /// Check this first in a prefix that blocks a method, and let the method run when it's true. It's true while co-op
    /// applies a received message, so the prefix doesn't block that change, and before the session is running, such as
    /// while a client loads.
    /// </summary>
    bool IsOriginalAllowed();

    /// <summary>
    /// Lets originals run on this thread until disposed. Only for applying a received message, never for the server's own logic,
    /// otherwise its side effects don't replicate.
    /// </summary>
    IDisposable AllowOriginals();
}
