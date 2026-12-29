using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using Newtonsoft.Json;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Commands;

/// <summary>Compare the owner, observer and server without changing the clue rolls or the duel.</summary>
internal sealed class TheSpyPartyStateCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public TheSpyPartyStateCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.issues.spy";
    public string Name => "state";
    public string Description => "Shows the spy, clues, pending duel and sent troops on this machine.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("giver_id", "Lord offering the issue.") };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");

        var issue = giver.Issue as Issue;
        var quest = issue?.IssueQuest as Quest;
        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            state = issue?._issueState.ToString(),
            town = issue?._selectedSettlement.StringId,
            spy = quest?._selectedSpy.CharacterObject?.StringId,
            started = quest != null && Campaign.Current.QuestManager._quests.Contains(quest),
            journal = quest?.JournalEntries.Select(entry => entry.LogText.GetID()).ToArray(),
            chance = quest?._giveClueChange,
            suspects = quest?._addSpyNpcsToSettlement,
            pending = quest?._startFightWithSpy,
            result = quest?._checkForBattleResult,
            companion = issue?.AlternativeSolutionHero?.StringId,
            sent = issue?.AlternativeSolutionSentTroops.TotalManCount,
            risk = issue?._failureChance,
        }));
    }
}
