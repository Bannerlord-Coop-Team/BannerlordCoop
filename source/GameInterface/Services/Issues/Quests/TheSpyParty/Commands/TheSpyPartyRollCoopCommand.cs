using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Commands;

/// <summary>Exercise both native troop outcomes without skipping the due date or troop return.</summary>
internal sealed class TheSpyPartyRollCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public TheSpyPartyRollCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.issues.spy";
    public string Name => "roll";
    public string Description => "Sets the next companion result for an active Spy Among Us assignment.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("giver_id", "Lord offering the issue."),
        new ExpectedArgs("result", "success or fail"),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");
        if (giver.Issue is not Issue issue || !issue.IsSolvingWithAlternative)
            return new CoopCommandResult(false, "No companion is investigating for this lord.", "command_failed");
        if (args[1] != "success" && args[1] != "fail")
            return new CoopCommandResult(false, "Use success or fail.", "command_failed");

        // The native roll succeeds only when RandomFloat is strictly greater than the failure chance.
        issue._failureChance = args[1] == "success" ? -1f : 1f;
        return new CoopCommandResult(true, $"Companion result set to {args[1]} for the return date.");
    }
}
