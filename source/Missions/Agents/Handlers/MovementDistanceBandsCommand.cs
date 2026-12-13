using Common.Commands;

namespace Missions.Agents.Handlers;

/// <summary>Turns distance-banded movement rates on or off for what this client sends. Available in every build for benchmark A/B runs.</summary>
public sealed class MovementDistanceBandsCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.movement";

    public string Name => "distance_bands";

    public string Description => "Turns distance-banded movement send rates on or off for this client (on|off), or reports the state.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("state", "on or off. Omit to report the current state.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (args.Count > 0)
        {
            switch (args[0].ToLowerInvariant())
            {
                case "on":
                    MovementDistanceBands.Enabled = true;
                    break;
                case "off":
                    MovementDistanceBands.Enabled = false;
                    break;
                default:
                    return new CoopCommandResult(false, "Expected on or off.", "command_failed");
            }
        }

        return new CoopCommandResult(true, MovementDistanceBands.Enabled
            ? "MOVEMENT_DISTANCE_BANDS on"
            : "MOVEMENT_DISTANCE_BANDS off");
    }
}
