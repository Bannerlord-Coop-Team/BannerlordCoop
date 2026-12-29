using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Commands;

/// <summary>Makes the next companion roll reproducible while keeping the normal return and casualties.</summary>
internal class SnareTheWealthyTroopsCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public SnareTheWealthyTroopsCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.issues.snare";
    public string Name => "troops";
    public string Description => "Sets the result for the next scheduled return of the sent troops.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("giver", "Gang leader id."),
        new ExpectedArgs("outcome", "success or fail"),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");
        if (!(giver.Issue is Issue issue) || !issue.IsSolvingWithAlternative)
            return new CoopCommandResult(false, "No troops sent for this issue", "command_failed");
        if (args[1] != "success" && args[1] != "fail")
            return new CoopCommandResult(false, "Choose success or fail", "command_failed");

        // Vanilla tests RandomFloat > _failureChance, so zero would still allow failure.
        issue._failureChance = args[1] == "success" ? -1f : 1f;
        return new CoopCommandResult(true, $"Next troop result: {args[1]}");
    }
}
