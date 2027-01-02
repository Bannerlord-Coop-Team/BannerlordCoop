using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Commands;

/// <summary>Reports this machine's copy of a gang leader's Betting Fraud quest.</summary>
internal sealed class BettingFraudStateCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public BettingFraudStateCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.issues.betting_fraud";

    public string Name => "state";

    public string Description => "Reports this machine's copy of a Betting Fraud quest: directive, counts, thug state and counter offer.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "Name or id of the gang leader who gave the quest; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
        {
            return new CoopCommandResult(false, error, "command_failed");
        }

        if (!(giver.Issue?.IssueQuest is Quest quest))
        {
            return new CoopCommandResult(false, $"{giver.Name} has no Betting Fraud quest", "command_failed");
        }

        return new CoopCommandResult(true,
            $"BETTING_FRAUD ongoing={quest.IsOngoing} running={Campaign.Current.QuestManager.Quests.Contains(quest)} " +
            $"directive={quest._currentDirective} fixed={quest._fixedTournamentCount} minor={quest._minorOffensiveCount} " +
            $"after={quest._afterTournamentConversationState} endTalk={quest._startTournamentEndConversation} " +
            $"ready={quest._readyToStartTournament} thug={quest._thug?.StringId} counter={quest._counterOfferNotable?.StringId} " +
            $"counterDone={quest._counterOfferConversationDone} counterAccepted={quest._counterOfferAccepted} " +
            $"log={quest._startLog?.CurrentProgress} due={quest.QuestDueTime} security={giver.CurrentSettlement?.Town?.Security}");
    }
}
