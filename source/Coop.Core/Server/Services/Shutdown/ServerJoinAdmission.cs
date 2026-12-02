using System;

namespace Coop.Core.Server.Services.Shutdown;

/// <summary>Decides whether the server accepts new connections while a restart is pending.</summary>
public interface IServerJoinAdmission
{
    /// <summary>Whether new joins are currently accepted.</summary>
    bool IsOpen { get; }

    /// <summary>Starts accepting new joins again.</summary>
    void Open();

    /// <summary>Closes admission once a running <see cref="TryAdmit"/> has returned.</summary>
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
    // Volatile because the network poll thread reads it while the game thread changes it.
    private volatile bool isOpen = true;
    private volatile bool emptyStopPending;

    public bool IsOpen => isOpen && !emptyStopPending;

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

    public void Open() => isOpen = true;

    public void Close()
    {
        lock (admission)
        {
            isOpen = false;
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
