using Common;
using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Commands;

/// <summary>Locate a giver and compare the pair, village and quest journal before and after a search.</summary>
internal sealed class NotableWantsDaughterFoundStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;
    private readonly NotableWantsDaughterFoundCreationCaptureStrategy creation;

    public NotableWantsDaughterFoundStateCoopCommand(IObjectManager objects, NotableWantsDaughterFoundCreationCaptureStrategy creation)
    {
        this.objects = objects;
        this.creation = creation;
    }

    public string Prefix => "coop.debug.issues.daughter_found";
    public string Name => "state";
    public string Description => "Shows searches, suggests a giver and checks a quest hero by registered id.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "A daughter or rogue id printed during the search.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var output = new StringBuilder();
        if (args.Count > 0)
        {
            if (!objects.TryGetObject<Hero>(args[0], out var hero))
                return new CoopCommandResult(false, "Unknown hero", "command_failed");
            output.AppendLine($"hero={args[0]} state={hero.HeroState} hidden={hero.HiddenInEncyclopedia} " +
                $"childEntries={hero.Father?.Children.Count(child => child == hero)}");
        }

        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>())
        {
            objects.TryGetId(issue.IssueOwner, out var giver);
            var home = issue.IssueOwner.CurrentSettlement;
            output.AppendLine($"{issue.StringId} {issue._issueState} giver={giver} at={home?.StringId} " +
                $"town={home?.Village?.Bound?.Town?.StringId} power={issue.IssueOwner.Power}");
            if (issue.IssueQuest is not Quest quest) continue;

            objects.TryGetId(quest._daughterHero, out var daughter);
            objects.TryGetId(quest._rogueHero, out var rogue);
            var target = quest._targetVillage.Settlement;
            output.AppendLine($"target={target.StringId} village={quest._targetVillage.StringId} " +
                $"daughter={daughter} rogue={rogue} running={Campaign.Current.QuestManager.Quests.Contains(quest)} " +
                $"scouting={150f * quest._questDifficultyMultiplier} reward={quest.RewardGold} " +
                $"won={quest._didPlayerBeatRouge} logs={quest.JournalEntries.Count}");
        }

        if (ModInformation.IsServer && args.Count == 0)
        {
            var candidate = Hero.AllAliveHeroes.Where(h => h.IsRuralNotable && h.IsActive && h.Issue == null)
                .OrderByDescending(h => h.CurrentSettlement?.Village?.Bound?.StringId == "town_ES1")
                .FirstOrDefault(h => creation.TryBuildDebugCapture(h, out _));
            if (candidate != null && objects.TryGetId(candidate, out var id))
                output.AppendLine($"At {candidate.CurrentSettlement.StringId} use coop.debug.issues.give {id} {typeof(Issue).Name}");
        }
        return new CoopCommandResult(true, output.Length == 0 ? "No searches found" : output.ToString());
    }
}
