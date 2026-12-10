using Common.Logging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Sends the server's recruit count to the quest's owner.</summary>
internal interface IGangRecruitsProgress
{
    void Send(Quest quest);
}

/// <summary>Sends the server's recruit count, reward and requested amount flag to the owner's client.</summary>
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

    public void Send(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null)
        {
            Logger.Warning("Found no issue for {quest}, the recruit count was not sent", quest.StringId);
            return;
        }

        if (!ownerResolver.TryGetOwnerControllerId(issue, out var controllerId))
        {
            Logger.Warning("Found no owner of {issue} for {quest}, the recruit count was not sent", issue.StringId,
                quest.StringId);
            return;
        }

        // The owner is offline, they get the count from the save when they join
        if (!players.TryGetPeer(controllerId, out var peer))
        {
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
        {
            return;
        }

        network.Send(peer, new NetworkGangRecruitsProgress(issueOwnerId, issue.StringId, quest._deliveredRecruitCount,
            quest._rewardGold, quest._playerReachedRequestedAmount));
    }
}
