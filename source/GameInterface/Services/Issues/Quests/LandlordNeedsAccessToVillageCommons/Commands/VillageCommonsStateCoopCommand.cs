using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Commands;

/// <summary>Shows the local journal, party identities and battle protection for live verification.</summary>
internal class VillageCommonsStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;

    public VillageCommonsStateCoopCommand(IObjectManager objects) => this.objects = objects;

    public string Prefix => "coop.debug.issues.village_commons";
    public string Name => "state";
    public string Description => "Lists pasture issues and their local party bindings.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var output = new StringBuilder();
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>())
        {
            output.Append($"{issue.StringId} target={issue._targetSettlement.StringId} state={issue._issueState}");
            if (issue.IssueQuest is Quest quest)
            {
                var running = Campaign.Current.QuestManager.Quests.Contains(quest);
                var battle = quest._rivalMobileParty?.MapEvent;
                output.Append($" running={running} logs={quest.JournalEntries.Count} gold={quest._rewardGold} " +
                    $"escort={Describe(quest._herdersMobileParty)} rival={Describe(quest._rivalMobileParty)} " +
                    $"battle={battle?.StringId} protected={battle?.IsInvulnerable}");
            }
            output.AppendLine();
        }
        return new CoopCommandResult(true, output.Length == 0 ? "No pasture issues" : output.ToString());
    }

    private string Describe(MobileParty party)
    {
        if (party == null) return "none";
        return objects.TryGetId(party, out var id) ? $"{id}/{party.Party.MapEventSide?.MissionSide}" : "unregistered";
    }
}
