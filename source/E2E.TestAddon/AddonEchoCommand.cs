using Coop.Api.Commands;

namespace E2E.TestAddon;

/// <summary>Echoes its argument, so a test can run an addon command through co-op's command registry.</summary>
public class AddonEchoCommand : ICoopCommand
{
    public string Prefix => "coop.testaddon";
    public string Name => "echo";
    public string Description => "Echoes the value.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("value", "The value to echo.") };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => CoopCommandResult.Ok(args[0]);
}
