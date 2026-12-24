using System;
using System.Threading;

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

    /// <summary>
    /// Waits for an in-flight registration, then closes admission. Disposing <paramref name="emptyStopHold"/> lifts only this
    /// closure, not the countdown's. False when admission was already closed.
    /// </summary>
    bool TryCloseForEmptyStop(out IDisposable emptyStopHold);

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

    public bool TryCloseForEmptyStop(out IDisposable emptyStopHold)
    {
        emptyStopHold = null;
        lock (admission)
        {
            if (!IsOpen) return false;

            emptyStopPending = true;
            emptyStopHold = new EmptyStopHold(this);
            return true;
        }
    }

    private void ReleaseEmptyStop() => emptyStopPending = false;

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

    /// <summary>Lifts the empty-stop closure at most once, whichever release path disposes it first.</summary>
    private sealed class EmptyStopHold : IDisposable
    {
        private ServerJoinAdmission owner;

        public EmptyStopHold(ServerJoinAdmission owner)
        {
            this.owner = owner;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref owner, null)?.ReleaseEmptyStop();
        }
    }
}
