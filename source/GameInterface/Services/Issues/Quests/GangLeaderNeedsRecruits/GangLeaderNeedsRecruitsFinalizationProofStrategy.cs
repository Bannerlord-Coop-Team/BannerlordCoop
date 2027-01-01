using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// Pays the gang leader's reward when the server counted the requested recruits, otherwise sends the owner the
/// server's count so their pay line goes away.
/// </summary>
internal class GangLeaderNeedsRecruitsFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderNeedsRecruitsFinalizationProofStrategy>();

    private readonly IGangRecruitsProgress progress;

    public GangLeaderNeedsRecruitsFinalizationProofStrategy(IGangRecruitsProgress progress)
    {
        this.progress = progress;
    }

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest recruitsQuest))
        {
            return false;
        }

        if ((GangLeaderNeedsRecruitsBranch)proof != GangLeaderNeedsRecruitsBranch.Paid)
        {
            return false;
        }

        if (!recruitsQuest.IsOngoing || !recruitsQuest._playerReachedRequestedAmount)
        {
            Logger.Warning("Refused the payment of {quest}: the server counted {delivered} of {requested} recruits",
                recruitsQuest.StringId, recruitsQuest._deliveredRecruitCount, recruitsQuest._requestedRecruitCount);
            progress.Send(recruitsQuest);
            return true;
        }

        recruitsQuest.ApplyQuestSuccessConsequences();
        recruitsQuest.CompleteQuestWithSuccess();
        return true;
    }
}
