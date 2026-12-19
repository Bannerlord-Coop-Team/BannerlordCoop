using Coop.Api.Commands;
using System;

namespace Common.Commands;

/// <summary>A successful result for work that finishes later. The console that ran the command observes <see cref="Completion"/>.</summary>
public sealed class DeferredCoopCommandResult : CoopCommandResult
{
    public DeferredCoopCommandResult(string acknowledgement, CoopCommandCompletion completion)
        : base(true, acknowledgement)
    {
        Completion = completion;
    }

    /// <summary>The final outcome for a command whose initial result acknowledges accepted work.</summary>
    public CoopCommandCompletion Completion { get; }
}

/// <summary>Delivers a deferred command result before the operation can exit the host.</summary>
/// <remarks>Use on the game thread. Both methods can invoke observers synchronously.</remarks>
public sealed class CoopCommandCompletion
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
