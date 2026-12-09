using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network.Messages;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Interfaces;
using Helpers;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// Counts the gang leader's recruits on the server. The owner's client runs the hand-in screen and its party screen
/// commit takes the troops on the server, so the server counts what that commit took and sends its count back, which
/// the owner's client applies.
/// </summary>
internal class GangRecruitsHandInHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangRecruitsHandInHandler>();

    private readonly Dictionary<NetPeer, IssueBase> pendingHandIns = new Dictionary<NetPeer, IssueBase>();
    private readonly IMessageBroker messageBroker;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly ITroopRosterInterface rosters;
    private readonly IGangRecruitsProgress progress;

    public GangRecruitsHandInHandler(
        IMessageBroker messageBroker,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        IIssueConversationGuard conversationGuard,
        ITroopRosterInterface rosters,
        IGangRecruitsProgress progress)
    {
        this.messageBroker = messageBroker;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.conversationGuard = conversationGuard;
        this.rosters = rosters;
        this.progress = progress;

        messageBroker.Subscribe<RequestGangRecruitsHandIn>(Handle_RequestHandIn);
        messageBroker.Subscribe<PartyDoneLogicApplied>(Handle_PartyDoneLogicApplied);
        messageBroker.Subscribe<PartyDoneLogicRejected>(Handle_PartyDoneLogicRejected);
        messageBroker.Subscribe<NetworkGangRecruitsProgress>(Handle_Progress);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_Disconnected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestGangRecruitsHandIn>(Handle_RequestHandIn);
        messageBroker.Unsubscribe<PartyDoneLogicApplied>(Handle_PartyDoneLogicApplied);
        messageBroker.Unsubscribe<PartyDoneLogicRejected>(Handle_PartyDoneLogicRejected);
        messageBroker.Unsubscribe<NetworkGangRecruitsProgress>(Handle_Progress);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_Disconnected);
    }

    private void Handle_RequestHandIn(MessagePayload<RequestGangRecruitsHandIn> payload)
    {
        if (!(payload.Who is NetPeer peer))
        {
            return;
        }

        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _))
            {
                return;
            }

            if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
            {
                Logger.Warning("Refused the recruit hand-in of {issue} because the quest is no longer running", data.IssueId);
                return;
            }

            if (!ownerResolver.TryResolveRequestingOwner(issue, peer, out _, out _, out _))
            {
                return;
            }

            pendingHandIns[peer] = issue;
        }, context: nameof(GangRecruitsHandInHandler));
    }

    // Published on the game thread right after the server applied a party screen commit
    private void Handle_PartyDoneLogicApplied(MessagePayload<PartyDoneLogicApplied> payload)
    {
        var data = payload.What;
        if (data.Requester == null || !pendingHandIns.TryGetValue(data.Requester, out var issue))
        {
            return;
        }

        pendingHandIns.Remove(data.Requester);
        if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
        {
            Logger.Warning("Skipped the recruit hand-in of {issue} because the quest is no longer running", issue.StringId);
            return;
        }

        // The owner's client already counted the hand-in, so it gets the server's count back
        if (data.Mode != PartyScreenHelper.PartyScreenMode.TroopsManage)
        {
            Logger.Warning("Skipped the recruit hand-in of {issue} because the commit was in {mode} mode",
                issue.StringId, data.Mode);
            progress.Send(quest);
            return;
        }

        progress.Count(quest, rosters.UnpackTroopRosterData(data.MemberDelta));
        progress.Send(quest);
    }

    // The owner's client already counted the refused hand-in, so it gets the server's count back
    private void Handle_PartyDoneLogicRejected(MessagePayload<PartyDoneLogicRejected> payload)
    {
        var requester = payload.What.Requester;
        if (requester == null || !pendingHandIns.TryGetValue(requester, out var issue))
        {
            return;
        }

        pendingHandIns.Remove(requester);
        if (issue.IssueQuest is Quest quest)
        {
            progress.Send(quest);
        }
    }

    private void Handle_Disconnected(MessagePayload<PlayerDisconnected> payload)
    {
        var peer = payload.What.PlayerId;
        GameThread.RunSafe(() => pendingHandIns.Remove(peer), context: nameof(GangRecruitsHandInHandler));
    }

    private void Handle_Progress(MessagePayload<NetworkGangRecruitsProgress> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest))
            {
                return;
            }

            using var replay = new AllowedThread();
            using var journalReplay = new QuestJournalReplay();
            quest._deliveredRecruitCount = data.Delivered;
            quest._rewardGold = data.RewardGold;
            quest._playerReachedRequestedAmount = data.ReachedRequestedAmount;
            quest._questProgressLogTest?.UpdateCurrentProgress(data.Delivered);
        }, data.IssueOwnerId), context: nameof(GangRecruitsHandInHandler));
    }
}
