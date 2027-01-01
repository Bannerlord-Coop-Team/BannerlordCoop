using Common;
using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Commands;

/// <summary>Replaces the directive the thug rolled on the owner's client, before the owner joins the tournament.</summary>
internal sealed class BettingFraudDirectiveCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public BettingFraudDirectiveCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.issues.betting_fraud";

    public string Name => "directive";

    public string Description => "Sets the owner's Betting Fraud directive while the thug's answers are on screen: 2 loses at the 3rd round, 3 at the 4th, 4 wins.";

    public CoopCommandSide Side => CoopCommandSide.Client;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "Name or id of the gang leader who gave the quest; quote names with spaces."),
        new ExpectedArgs("directive", "2, 3 or 4."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (ModInformation.IsServer)
        {
            return new CoopCommandResult(false, "Run this on the owner's client.", "command_failed");
        }

        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
        {
            return new CoopCommandResult(false, error, "command_failed");
        }

        if (!(giver.Issue?.IssueQuest is Quest quest) || !int.TryParse(args[1], out var directive) || directive < 2 || directive > 4)
        {
            return new CoopCommandResult(false, $"{giver.Name} has no Betting Fraud quest or the directive is not 2, 3 or 4", "command_failed");
        }

        quest._currentDirective = (Directives)directive;
        return new CoopCommandResult(true, $"BETTING_FRAUD directive={quest._currentDirective}");
    }
}
