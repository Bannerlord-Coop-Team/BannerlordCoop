namespace Coop.Api.Commands;

/// <summary>A console command, run as <c>Prefix.Name</c>. Co-op registers every one an addon defines.</summary>
public interface ICoopCommand
{
    /// <summary>The start of the command's name, which must begin with <c>coop</c>, for example <c>coop.debug</c>.</summary>
    string Prefix { get; }

    /// <summary>The last part of the command's name, with no dots or whitespace.</summary>
    string Name { get; }

    /// <summary>What the command does, shown in the command list.</summary>
    string Description { get; }

    /// <summary>Where the command may run.</summary>
    CoopCommandSide Side { get; }

    /// <summary>The arguments the command takes, in order. Use an empty array for none.</summary>
    IExpectedArgs[] ExpectedArgs { get; }

    /// <summary>
    /// Runs the command on the game thread, with arguments already checked against <see cref="ExpectedArgs"/> and trimmed.
    /// An exception is logged and reported as <c>command_failed</c>.
    /// </summary>
    CoopCommandResult ProcessCommand(ICoopCommandArgs args);
}
