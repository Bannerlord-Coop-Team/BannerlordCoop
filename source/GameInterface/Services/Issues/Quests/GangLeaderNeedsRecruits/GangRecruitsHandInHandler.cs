using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Interfaces;
using Helpers;
using LiteNetLib;
using Serilog;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// Counts the gang leader's recruits on the server. The owner's client runs the hand-in screen and its party screen
/// commit names the hand-in and takes the troops on the server, so the server counts what that commit took and sends
/// its count back, which the owner's client applies.
/// </summary>
internal class GangRecruitsHandInHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangRecruitsHandInHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly ITroopRosterInterface rosters;
    private readonly IGangRecruitsCounter counter;
    private readonly IGangRecruitsProgress progress;

    public GangRecruitsHandInHandler(
        IMessageBroker messageBroker,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        ITroopRosterInterface rosters,
        IGangRecruitsCounter counter,
        IGangRecruitsProgress progress)
    {
        this.messageBroker = messageBroker;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.rosters = rosters;
        this.counter = counter;
        this.progress = progress;

        messageBroker.Subscribe<PartyDoneLogicApplied>(Handle_PartyDoneLogicApplied);
        messageBroker.Subscribe<PartyDoneLogicRejected>(Handle_PartyDoneLogicRejected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PartyDoneLogicApplied>(Handle_PartyDoneLogicApplied);
        messageBroker.Unsubscribe<PartyDoneLogicRejected>(Handle_PartyDoneLogicRejected);
    }

    // Published on the game thread right after the server applied a party screen commit's member roster delta
    private void Handle_PartyDoneLogicApplied(MessagePayload<PartyDoneLogicApplied> payload)
    {
        var data = payload.What;
        if (!TryGetHandInQuest(data.Requester, data.HandInIssueOwnerId, data.HandInIssueId, out var quest))
        {
            return;
        }

        if (!quest.IsOngoing)
        {
            // An ended quest has no running count left to correct on the owner's client
            Logger.Warning("Skipped the recruit hand-in of {quest} because the quest is no longer running", quest.StringId);
            return;
        }

        if (data.Mode != PartyScreenHelper.PartyScreenMode.TroopsManage)
        {
            Logger.Warning("Skipped the recruit hand-in of {quest} because the commit was in {mode} mode",
                quest.StringId, data.Mode);
            progress.Send(quest);
            return;
        }

        counter.Count(quest, rosters.UnpackTroopRosterData(data.MemberDelta));
        progress.Send(quest);
    }

    // The owner's client already counted the refused hand-in, so it gets the server's count back
    private void Handle_PartyDoneLogicRejected(MessagePayload<PartyDoneLogicRejected> payload)
    {
        var data = payload.What;
        if (TryGetHandInQuest(data.Requester, data.HandInIssueOwnerId, data.HandInIssueId, out var quest))
        {
            progress.Send(quest);
        }
    }

    private bool TryGetHandInQuest(NetPeer requester, string issueOwnerId, string issueId, out Quest quest)
    {
        quest = null;
        if (issueId == null)
        {
            return false;
        }

        if (!issueResolver.TryResolve(issueOwnerId, issueId, out _, out var issue, out _))
        {
            return false;
        }

        // A hand-in for another quest type is not this handler's
        if (!(issue.IssueQuest is Quest handInQuest))
        {
            return false;
        }

        if (!ownerResolver.TryResolveRequestingOwner(issue, requester, out _, out _, out _))
        {
            return false;
        }

        quest = handInQuest;
        return true;
    }
}
