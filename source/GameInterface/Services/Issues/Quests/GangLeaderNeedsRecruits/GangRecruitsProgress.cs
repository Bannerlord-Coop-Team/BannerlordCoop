using Common.Logging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// Sends the owner's recruit hand-in to the server, and the server's recruit count back to the owner.
/// </summary>
internal interface IGangRecruitsProgress
{
    void RequestHandIn(Quest quest);

    void Send(Quest quest);
}

internal class GangRecruitsProgress : IGangRecruitsProgress
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangRecruitsProgress>();

    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager players;

    public GangRecruitsProgress(INetwork network, IObjectManager objectManager, IIssueOwnerResolver ownerResolver,
        IPlayerManager players)
    {
        this.network = network;
        this.objectManager = objectManager;
        this.ownerResolver = ownerResolver;
        this.players = players;
    }

    public void RequestHandIn(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null)
        {
            Logger.Warning("Found no issue for {quest}, the recruit hand-in was not sent", quest.StringId);
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
        {
            return;
        }

        network.SendAll(new RequestGangRecruitsHandIn(issueOwnerId, issue.StringId));
    }

    public void Send(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !ownerResolver.TryGetOwnerControllerId(issue, out var controllerId) ||
            !players.TryGetPeer(controllerId, out var peer) ||
            !objectManager.TryGetIdWithLogging(quest.QuestGiver, out var giverId))
        {
            return;
        }

        network.Send(peer, new NetworkGangRecruitsProgress(giverId, issue.StringId, quest._deliveredRecruitCount,
            quest._rewardGold, quest._playerReachedRequestedAmount));
    }
}
