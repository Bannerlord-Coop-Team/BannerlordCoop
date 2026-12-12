using System;

namespace Common.Commands;

/// <summary>Delivers a deferred command result before the operation can exit the host.</summary>
/// <remarks>Use on the game thread. Both methods can invoke observers synchronously.</remarks>
public sealed class CoopCommandCompletion
{
    private CoopCommandResult result;
    private Action<CoopCommandResult> observers;

    public void Observe(Action<CoopCommandResult> observer)
    {
        if (result == null) observers += observer;
        else observer(result);
    }

    public void Complete(CoopCommandResult outcome)
    {
        if (result != null) return;
        result = outcome;
        var notify = observers;
        observers = null;
        notify?.Invoke(outcome);
    }
}
