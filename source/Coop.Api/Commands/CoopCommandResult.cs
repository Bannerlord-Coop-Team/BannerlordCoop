using System;

namespace Coop.Api.Commands;

/// <summary>What a <see cref="ICoopCommand"/> reports back to the console that ran it.</summary>
public sealed class CoopCommandResult
{
    /// <summary>A failed result needs an <paramref name="errorCode"/>, and a successful one can't have one.</summary>
    public CoopCommandResult(bool succeeded, string output, string errorCode = null)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (succeeded && errorCode != null)
            throw new ArgumentException("A successful command result cannot have an error code.", nameof(errorCode));
        if (!succeeded && string.IsNullOrWhiteSpace(errorCode))
            throw new ArgumentException("A failed command result must have an error code.", nameof(errorCode));

        Succeeded = succeeded;
        Output = output;
        ErrorCode = errorCode;
    }

    /// <summary>A successful result for work that finishes later, which <paramref name="completion"/> then reports.</summary>
    internal CoopCommandResult(string acknowledgement, CoopCommandCompletion completion)
        : this(true, acknowledgement)
    {
        Completion = completion;
    }

    /// <summary>A successful result that shows <paramref name="output"/> in the console.</summary>
    public static CoopCommandResult Ok(string output) => new CoopCommandResult(true, output);

    /// <summary>A failed result that shows <paramref name="output"/> in the console.</summary>
    public static CoopCommandResult Fail(string output, string errorCode = "command_failed") =>
        new CoopCommandResult(false, output, errorCode);

    /// <summary>Whether the command did what it was asked.</summary>
    public bool Succeeded { get; }

    /// <summary>The text shown in the console.</summary>
    public string Output { get; }

    /// <summary>A short machine-readable reason, such as <c>invalid_arguments</c>, or null when the command succeeded.</summary>
    public string ErrorCode { get; }

    /// <summary>The final outcome for a command whose initial result acknowledges accepted work.</summary>
    internal CoopCommandCompletion Completion { get; }
}
