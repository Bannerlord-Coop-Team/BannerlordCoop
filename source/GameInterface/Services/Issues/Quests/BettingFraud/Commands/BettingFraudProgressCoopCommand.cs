using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Commands;

/// <summary>Sets the fixed and minor offense counts of a Betting Fraud quest on the server and its owner, and optionally the thug's next talk.</summary>
internal sealed class BettingFraudProgressCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IBettingFraudProgressHandler progress;

    public BettingFraudProgressCoopCommand(ICommandObjectResolver resolver, IBettingFraudProgressHandler progress)
    {
        this.resolver = resolver;
        this.progress = progress;
    }

    public string Prefix => "coop.debug.issues.betting_fraud";

    public string Name => "progress";

    public string Description => "Sets a Betting Fraud quest's fixed tournament and minor offense counts, to reach the counter offer or the last tournaments sooner.";

    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "Name or id of the gang leader who gave the quest; quote names with spaces."),
        new ExpectedArgs("fixed", "Fixed tournaments, 0 to 4."),
        new ExpectedArgs("minor", "Minor offenses, 0 or 1."),
        new ExpectedArgs("state", "Thug talk to open next, as a judged tournament would: BigReward, SecondMinorOffense or MajorOffense.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
        {
            return new CoopCommandResult(false, error, "command_failed");
        }

        if (!(giver.Issue?.IssueQuest is Quest quest) || !int.TryParse(args[1], out var fixedCount) ||
            !int.TryParse(args[2], out var minorCount))
        {
            return new CoopCommandResult(false, $"{giver.Name} has no Betting Fraud quest or the counts are not numbers", "command_failed");
        }

        var state = ConversationState.None;
        if (args.Count > 3 && !System.Enum.TryParse(args[3], out state))
        {
            return new CoopCommandResult(false, $"{args[3]} is not a thug talk", "command_failed");
        }

        quest._fixedTournamentCount = fixedCount;
        quest._minorOffensiveCount = minorCount;
        quest._startLog?.UpdateCurrentProgress(fixedCount);
        if (state != ConversationState.None)
        {
            quest._afterTournamentConversationState = state;
            quest._currentDirective = Quest.Directives.None;
        }

        progress.SendProgress(quest, state);
        return new CoopCommandResult(true, $"BETTING_FRAUD fixed={fixedCount} minor={minorCount} state={state}");
    }
}
