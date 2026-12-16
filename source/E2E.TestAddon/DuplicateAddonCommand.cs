using Coop.Api.Commands;
using System;

namespace E2E.TestAddon;

/// <summary>
/// Reuses co-op's own command name, so every test environment checks that co-op skips a bad addon command instead of
/// failing to start.
/// </summary>
public class DuplicateAddonCommand : ICoopCommand
{
    public string Prefix => "coop.addons";
    public string Name => "list";
    public string Description => "Clashes with co-op's coop.addons.list.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => CoopCommandResult.Fail("The addon's duplicate ran.");
}
