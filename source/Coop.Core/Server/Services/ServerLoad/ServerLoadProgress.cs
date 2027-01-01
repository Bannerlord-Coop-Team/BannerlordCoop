namespace Coop.Core.Server.Services.ServerLoad;

/// <summary>Holds a join hold the hosting controller sets on a listening server, refusing joins with its progress until cleared.</summary>
/// <remarks>The socket only opens once the campaign is loaded, so an external waker answers joins during the cold start.</remarks>
public interface IServerLoadProgress
{
    /// <summary>Progress from 0 through 100 while joins are held, or null once they are admitted.</summary>
    byte? Current { get; }

    /// <summary>Holds joins, refusing them with <paramref name="progress"/>.</summary>
    void Report(byte progress);

    /// <summary>Releases the hold so joins are admitted again.</summary>
    void Complete();
}

/// <inheritdoc cref="IServerLoadProgress"/>
public class ServerLoadProgress : IServerLoadProgress
{
    private const int Loaded = -1;

    // The poll thread reads it while a command thread writes; byte? can't be volatile, so an int with -1 for loaded.
    private volatile int progress = Loaded;

    public byte? Current
    {
        get
        {
            int value = progress;
            return value == Loaded ? null : (byte?)value;
        }
    }

    public void Report(byte progress) => this.progress = progress;

    public void Complete() => progress = Loaded;
}
