using System;

namespace Coop.Core.Server.Services.Shutdown;

/// <summary>Decides whether the server accepts new connections while a restart countdown or an empty stop holds joins closed.</summary>
public interface IServerJoinAdmission
{
    /// <summary>Whether new joins are currently accepted.</summary>
    bool IsOpen { get; }

    /// <summary>Whether an empty stop is holding admission closed.</summary>
    bool IsEmptyStopPending { get; }

    /// <summary>Releases the restart countdown's admission closure.</summary>
    void Open();

    /// <summary>Closes admission for the restart countdown after a running <see cref="TryAdmit"/> returns.</summary>
    void Close();

    /// <summary>Waits for an in-flight registration and holds admission closed if it was open.</summary>
    bool TryCloseForEmptyStop();

    /// <summary>Releases the empty-stop fence while preserving the countdown's admission decision.</summary>
    void ReleaseEmptyStop();

    /// <summary>Runs <paramref name="register"/> only while admission is open, and holds off <see cref="Close"/> until it returns.</summary>
    bool TryAdmit(Action register);
}

/// <inheritdoc cref="IServerJoinAdmission"/>
public class ServerJoinAdmission : IServerJoinAdmission
{
    // Close takes this on the game thread, so a registration running under it must not wait for the game thread.
    private readonly object admission = new object();
    // Volatile because the network poll thread reads these while the game thread changes them.
    private volatile bool countdownAllowsJoins = true;
    private volatile bool emptyStopPending;

    public bool IsOpen => countdownAllowsJoins && !emptyStopPending;

    public bool IsEmptyStopPending => emptyStopPending;

    public bool TryCloseForEmptyStop()
    {
        lock (admission)
        {
            if (!IsOpen) return false;
            emptyStopPending = true;
            return true;
        }
    }

    public void ReleaseEmptyStop() => emptyStopPending = false;

    public void Open() => countdownAllowsJoins = true;

    public void Close()
    {
        lock (admission)
        {
            countdownAllowsJoins = false;
        }
    }

    public bool TryAdmit(Action register)
    {
        lock (admission)
        {
            if (!IsOpen) return false;

            register();
            return true;
        }
    }
}
