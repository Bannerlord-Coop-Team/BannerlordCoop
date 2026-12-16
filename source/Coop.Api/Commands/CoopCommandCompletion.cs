using System;

namespace Coop.Api.Commands;

/// <summary>Delivers a deferred command result before the operation can exit the host.</summary>
/// <remarks>Use on the game thread. Both methods can invoke observers synchronously.</remarks>
internal sealed class CoopCommandCompletion
{
    private CoopCommandResult result;
    private Action<CoopCommandResult> observers;

    /// <summary>Observes the final result, immediately if it is already available.</summary>
    public void Observe(Action<CoopCommandResult> observer)
    {
        if (result == null) observers += observer;
        else observer(result);
    }

    /// <summary>Publishes the first result to observers. Subsequent calls leave that result in place.</summary>
    public void Complete(CoopCommandResult outcome)
    {
        if (result != null) return;
        result = outcome;
        var notify = observers;
        observers = null;
        notify?.Invoke(outcome);
    }
}
