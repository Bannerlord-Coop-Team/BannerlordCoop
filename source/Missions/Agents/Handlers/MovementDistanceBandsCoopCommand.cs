using Common.Commands;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

/// <summary>Turns distance-banded movement rates on or off for what this client sends in the current mission. Available in every build for benchmark A/B runs.</summary>
public sealed class MovementDistanceBandsCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.movement";

    public string Name => "distance_bands";

    public string Description => "Turns distance-banded movement send rates on or off for this client's current mission (on|off), or reports the state.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("state", "on or off. Omit to report the current state.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        IAgentMovementHandler handler = Mission.Current?
            .GetMissionBehavior<CoopMissionController>()?
            .AgentMovementHandler;
        if (handler == null)
            return new CoopCommandResult(false, "No active co-op mission movement handler.", "command_failed");

        if (args.Count > 0)
        {
            switch (args[0].ToLowerInvariant())
            {
                case "on":
                    handler.DistanceBandsEnabled = true;
                    break;
                case "off":
                    handler.DistanceBandsEnabled = false;
                    break;
                default:
                    return new CoopCommandResult(false, "Expected on or off.", "command_failed");
            }
        }

        return new CoopCommandResult(true, handler.DistanceBandsEnabled
            ? "MOVEMENT_DISTANCE_BANDS on"
            : "MOVEMENT_DISTANCE_BANDS off");
    }
}
