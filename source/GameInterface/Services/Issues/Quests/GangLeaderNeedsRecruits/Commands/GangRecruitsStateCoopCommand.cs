using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits.Commands;

/// <summary>Reports this machine's copy of a gang leader's recruits quest.</summary>
internal sealed class GangRecruitsStateCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public GangRecruitsStateCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.issues.gang_leader_needs_recruits";

    public string Name => "state";

    public string Description => "Reports this machine's copy of a gang leader's recruits quest: requested, delivered, reward, whether the pay line is unlocked and the journal progress.";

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

        if (giver.Issue == null)
        {
            return new CoopCommandResult(false, $"{giver.Name} has no issue", "command_failed");
        }

        if (!(giver.Issue.IssueQuest is Quest quest))
        {
            return new CoopCommandResult(true,
                $"GANG_RECRUITS issue={giver.Issue.GetType().Name} taken={giver.Issue.IsOngoingWithoutQuest} alternative={giver.Issue.IsSolvingWithAlternative} no quest here");
        }

        var log = quest._questProgressLogTest;
        return new CoopCommandResult(true,
            $"GANG_RECRUITS ongoing={quest.IsOngoing} requested={quest._requestedRecruitCount} delivered={quest._deliveredRecruitCount} " +
            $"reward={quest._rewardGold} reached={quest._playerReachedRequestedAmount} " +
            $"journal={(log == null ? "none" : $"{log.CurrentProgress}/{log.Range}")} due={quest.QuestDueTime} " +
            $"running={Campaign.Current.QuestManager.Quests.Contains(quest)}");
    }
}
