using Common.Network;
using System;

namespace Coop.Core.Server.Services.ServerLoad;

/// <summary>Holds the server's boot progress, which connection requests are refused with until loading completes.</summary>
public interface IServerLoadProgress
{
    /// <summary>Progress from 0 through 100 while the server is loading, or null once it accepts joins.</summary>
    byte? Current { get; }

    /// <summary>Marks the server as loading at <paramref name="progress"/>, capped at 100.</summary>
    void Report(byte progress);

    /// <summary>Marks loading as finished so joins are admitted again.</summary>
    void Complete();
}

/// <inheritdoc cref="IServerLoadProgress"/>
public class ServerLoadProgress : IServerLoadProgress
{
    private const int Loaded = -1;

    // Volatile because the network poll thread reads it while a command thread reports.
    private volatile int progress = Loaded;

    public byte? Current
    {
        get
        {
            int value = progress;
            return value == Loaded ? null : (byte?)value;
        }
    }

    public void Report(byte progress) => this.progress = Math.Min(progress, ConnectionRejectPayload.MaxLoadProgress);

    public void Complete() => progress = Loaded;
}
