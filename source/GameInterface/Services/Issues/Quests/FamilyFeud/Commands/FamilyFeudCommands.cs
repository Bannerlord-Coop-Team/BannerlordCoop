using Coop.Api.Commands;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using SandBox.Issues;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Commands;

/// <summary>Find an eligible giver and a neighboring village in the loaded campaign.</summary>
internal sealed class FamilyFeudFindGiverCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;
    private readonly IQuestTypeRegistry registry;

    public FamilyFeudFindGiverCoopCommand(IObjectManager objects, IQuestTypeRegistry registry)
    {
        this.objects = objects;
        this.registry = registry;
    }

    public string Prefix => "coop.debug.issues.family_feud";
    public string Name => "find_giver";
    public string Description => "Finds a Family Feud offer, preferring villages bound to Danustica.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!registry.IsRegistered(typeof(Issue)))
            return new CoopCommandResult(false, "Family Feud is disabled", "command_failed");

        var behavior = Campaign.Current.GetCampaignBehavior<FamilyFeudIssueBehavior>();
        foreach (var village in Village.All.OrderByDescending(v => v.Bound?.StringId == "town_ES1"))
        {
            if (village.Bound?.Town == null || village.Settlement.IsRaided || village.Settlement.IsUnderRaid) continue;
            foreach (var giver in village.Settlement.Notables)
            {
                if (giver.Issue != null || giver.CurrentSettlement != village.Settlement ||
                    !behavior.ConditionsHold(giver, out var target, out var notable) ||
                    !objects.TryGetId(giver, out var id) || !objects.TryGetId(notable, out var notableId)) continue;

                return new CoopCommandResult(true,
                    $"giver={giver.Name} in {village.Settlement.Name} ({village.Settlement.StringId}) " +
                    $"town={village.Bound.StringId} target={notable.Name} ({notableId}) in {target.Name} ({target.StringId})\n" +
                    $"coop.debug.issues.give {id} {nameof(FamilyFeudIssueBehavior.FamilyFeudIssue)}");
            }
        }
        return new CoopCommandResult(false, "No eligible pair of villages", "command_failed");
    }
}

/// <summary>Compare the local journal and companion with the server and a second player.</summary>
internal sealed class FamilyFeudStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objects;
    public FamilyFeudStateCoopCommand(IObjectManager objects) => this.objects = objects;

    public string Prefix => "coop.debug.issues.family_feud";
    public string Name => "state";
    public string Description => "Lists Family Feud participants and progress.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        string Id(Hero hero) => hero != null && objects.TryGetId(hero, out var id) ? id : "none";
        var output = new StringBuilder();
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>())
        {
            var town = issue.IssueOwner.CurrentSettlement?.Village?.Bound?.Town;
            output.Append($"{issue.StringId} {issue._issueState} giver={Id(issue.IssueOwner)} " +
                $"counter={Id(issue.CounterOfferHero)} target={Id(issue._targetNotable)} village={issue._targetVillage.StringId} " +
                $"security={town?.Security} prosperity={town?.Prosperity}");
            if (issue.IssueQuest is Quest quest)
            {
                var culprit = quest._culprit;
                output.Append($" running={Campaign.Current.QuestManager.Quests.Contains(quest)} logs={quest.JournalEntries.Count} " +
                    $"reward={quest._rewardGold} culprit={Id(culprit)} joined={quest._culpritJoinedPlayerParty} " +
                    $"clan={culprit.CompanionOf?.StringId} party={culprit.PartyBelongedTo?.StringId}");
            }
            if (issue.IsSolvingWithAlternative)
                output.Append($" companion={Id(issue.AlternativeSolutionHero)} sent={issue.AlternativeSolutionSentTroops.TotalManCount}");
            output.AppendLine();
        }
        return new CoopCommandResult(true, output.Length == 0 ? "No Family Feud issues" : output.ToString());
    }
}

/// <summary>Choose the risk roll for a dispatched companion without skipping the normal server return.</summary>
internal sealed class FamilyFeudTroopsCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    public FamilyFeudTroopsCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.issues.family_feud";
    public string Name => "troops";
    public string Description => "Sets the result for the next Family Feud troop return.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("giver", "Giver hero id."),
        new ExpectedArgs("result", "success or fail.")
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");
        if (giver.Issue is not Issue issue || !issue.IsSolvingWithAlternative || args[1] is not ("success" or "fail"))
            return new CoopCommandResult(false, "Send troops first, then choose success or fail.", "command_failed");

        issue._failureChance = args[1] == "success" ? -1f : 1f;
        return new CoopCommandResult(true, $"Set {issue.StringId} troop return to {args[1]}");
    }
}
