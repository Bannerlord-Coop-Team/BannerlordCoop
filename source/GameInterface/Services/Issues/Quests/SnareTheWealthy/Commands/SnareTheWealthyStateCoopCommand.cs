using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Commands;

/// <summary>Shows the local quest, party sides and clans for comparison during an encounter.</summary>
internal class SnareTheWealthyStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;

    public SnareTheWealthyStateCoopCommand(IObjectManager objects) => this.objects = objects;

    public string Prefix => "coop.debug.issues.snare";
    public string Name => "state";
    public string Description => "Lists local Snare the Wealthy issues and battle participants.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var output = new StringBuilder();
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>())
        {
            objects.TryGetId(issue._targetMerchantCharacter.HeroObject, out var merchant);
            output.Append($"{issue.StringId} state={issue._issueState} merchant={merchant} power={issue.IssueOwner.Power}");
            if (issue.IsSolvingWithAlternative)
                output.Append($" sent={issue.AlternativeSolutionSentTroops.TotalManCount} reward={issue.AlternativeSolutionReward}");
            if (issue.IssueQuest is Quest quest)
            {
                var running = Campaign.Current.QuestManager.Quests.Contains(quest);
                output.Append($" running={running} logs={quest.JournalEntries.Count} target={quest._targetSettlement.StringId}" +
                    $" rewards={quest.Reward1}/{quest.Reward2} choice={quest._playerChoice}" +
                    $" caravan={Describe(quest._caravanParty)} gang={Describe(quest._gangParty)}");
            }
            output.AppendLine();
        }
        return new CoopCommandResult(true, output.Length == 0 ? "No Snare the Wealthy issues" : output.ToString());
    }

    private string Describe(MobileParty party)
    {
        if (party == null) return "none";
        objects.TryGetId(party, out var id);
        return $"{id}/{party.CurrentSettlement?.StringId}/{party.DefaultBehavior}/{party.ActualClan?.StringId}/" +
            $"{party.MapEvent?.StringId}/{party.MapEventSide?.MissionSide}/{party.Party.NumberOfAllMembers}";
    }
}
