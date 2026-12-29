using Coop.Api.Commands;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using SandBox.Issues;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Commands;

/// <summary>Finds a usable pair of gang leaders and shows the party and hand-in state across a reconnect.</summary>
internal sealed class RivalGangStateCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IRivalGangBattleService battles;

    public RivalGangStateCoopCommand(ICommandObjectResolver resolver, IObjectManager objects,
        IIssueOwnerResolver owners, IRivalGangBattleService battles)
    {
        this.resolver = resolver;
        this.objects = objects;
        this.owners = owners;
        this.battles = battles;
    }

    public string Prefix => "coop.debug.issues.rival_gang";
    public string Name => "state";
    public string Description => "Lists the town's gang leaders, issue, fighter count and party roles.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("settlement_id", "Town name or id, such as town_ES1.")
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveSettlement(args[0], out var town, out var error) || !town.IsTown)
            return new CoopCommandResult(false, error ?? "Choose a town.", "command_failed");

        var output = new StringBuilder();
        var behavior = Campaign.Current.GetCampaignBehavior<RivalGangMovingInIssueBehavior>();
        output.AppendLine($"{town.Name} security={town.Town.Security}");
        foreach (var giver in town.Notables.Where(hero => hero.IsGangLeader && hero.IsAlive))
        {
            if (!objects.TryGetId(giver, out var giverId)) continue;
            output.AppendLine($"{giver.Name} id={giverId} power={giver.Power} issue={giver.Issue?.GetType().Name}");
            if (giver.Issue == null && giver.CurrentSettlement == town && behavior.GetRivalGangLeader(giver) != null)
                output.AppendLine($"coop.debug.issues.give {giverId} {nameof(RivalGangMovingInIssueBehavior.RivalGangMovingInIssue)}");
            if (!(giver.Issue is Issue issue)) continue;
            objects.TryGetId(issue.RivalGangLeader, out var rivalId);
            output.AppendLine($"rival={rivalId} taken={issue.IsSolvingWithQuest} alternative={issue.IsSolvingWithAlternative}");
            if (!(issue.IssueQuest is Quest quest)) continue;
            output.AppendLine($"prepared={quest._preparationsComplete} ready={quest._isReadyToBeFinalized} " +
                $"betrayed={quest._hasBetrayedQuestGiver} serverHandIn={battles.AwaitingHandIn(quest)} reward={quest.RewardGold}");
            if (!owners.TryResolveOwnerParty(issue, out var party)) continue;
            output.AppendLine($"members={party.MemberRoster.TotalManCount} healthy={party.MemberRoster.TotalHealthyCount} " +
                $"battle={party.MapEvent?.StringId} engineer={party.Engineer?.StringId} scout={party.Scout?.StringId} " +
                $"quartermaster={party.Quartermaster?.StringId} surgeon={party.Surgeon?.StringId}");
        }

        return new CoopCommandResult(true, output.ToString());
    }
}
