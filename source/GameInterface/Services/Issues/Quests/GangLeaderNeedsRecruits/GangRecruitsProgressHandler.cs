using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Applies the server's recruit count to the gang leader's quest on the owner's client.</summary>
internal class GangRecruitsProgressHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangRecruitsProgressHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueConversationGuard conversationGuard;

    public GangRecruitsProgressHandler(IMessageBroker messageBroker, IIssueResolver issueResolver,
        IIssueConversationGuard conversationGuard)
    {
        this.messageBroker = messageBroker;
        this.issueResolver = issueResolver;
        this.conversationGuard = conversationGuard;
        messageBroker.Subscribe<NetworkGangRecruitsProgress>(Handle_Progress);
    }

    public void Dispose() => messageBroker.Unsubscribe<NetworkGangRecruitsProgress>(Handle_Progress);

    private void Handle_Progress(MessagePayload<NetworkGangRecruitsProgress> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() => Apply(data), data.IssueOwnerId),
            context: nameof(GangRecruitsProgressHandler));
    }

    private void Apply(NetworkGangRecruitsProgress data)
    {
        if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _))
        {
            return;
        }

        if (!(issue.IssueQuest is Quest quest))
        {
            Logger.Warning("Skipped the recruit count of {issue} because its quest is not Gang Needs Recruits",
                data.IssueId);
            return;
        }

        using var replay = new AllowedThread();
        using var journalReplay = new QuestJournalReplay();
        quest._deliveredRecruitCount = data.Delivered;
        quest._rewardGold = data.RewardGold;
        quest._playerReachedRequestedAmount = data.ReachedRequestedAmount;
        quest._questProgressLogTest?.UpdateCurrentProgress(data.Delivered);
    }
}
