using Common;
using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Commands;

/// <summary>Find a usable offer and compare the house, captive and rescue progress across machines.</summary>
internal sealed class ProdigalSonStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;
    private readonly ProdigalSonCreationCaptureStrategy creation;

    public ProdigalSonStateCoopCommand(IObjectManager objects, ProdigalSonCreationCaptureStrategy creation)
    {
        this.objects = objects;
        this.creation = creation;
    }

    public string Prefix => "coop.debug.issues.prodigal_son";
    public string Name => "state";
    public string Description => "Shows rescues, suggests a giver on the server and checks a house after the issue ends.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("house_id", "The registered house id printed during the rescue.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var output = new StringBuilder();
        if (args.Count > 0)
        {
            if (!objects.TryGetObject<Location>(args[0], out var house))
                return new CoopCommandResult(false, "Unknown house", "command_failed");
            output.AppendLine($"house={args[0]} reserved={house.IsReserved} characters={house.GetCharacterList().Count()}");
        }

        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>())
        {
            objects.TryGetId(issue.IssueOwner, out var giver);
            objects.TryGetId(issue._targetHero, out var leader);
            objects.TryGetId(issue._prodigalSon, out var son);
            objects.TryGetId(issue._targetHouse, out var houseId);
            output.AppendLine($"{issue.StringId} {issue._issueState} giver={giver} at={issue.IssueOwner.CurrentSettlement?.StringId} " +
                $"son={son} {issue._prodigalSon.HeroState} leader={leader} town={issue._targetSettlement.StringId} " +
                $"house={houseId} reserved={issue._targetHouse.IsReserved}");
            if (issue.IssueQuest is Quest quest)
            {
                output.AppendLine($"running={Campaign.Current.QuestManager.Quests.Contains(quest)} difficulty={quest._questDifficulty} " +
                    $"debt={quest.DebtWithInterest} reward={quest.RewardGold} logs={quest.JournalEntries.Count}");
                if (ModInformation.IsClient)
                    output.AppendLine($"talked={quest._playerTalkedToTargetHero} tried={quest._playerTriedToPersuade} won={quest._isHouseFightFinished}");
            }
        }

        if (ModInformation.IsServer && args.Count == 0)
        {
            var candidate = Hero.AllAliveHeroes.FirstOrDefault(hero => hero.IsLord && hero.IsActive &&
                hero.CurrentSettlement?.IsTown == true && hero.CanHaveCampaignIssues() && creation.TryBuildDebugCapture(hero, out _));
            if (candidate != null && objects.TryGetId(candidate, out var id))
                output.AppendLine($"At {candidate.CurrentSettlement.StringId} use coop.debug.issues.give {id} {typeof(Issue).Name}");
        }
        return new CoopCommandResult(true, output.Length == 0 ? "No rescues found" : output.ToString());
    }
}
