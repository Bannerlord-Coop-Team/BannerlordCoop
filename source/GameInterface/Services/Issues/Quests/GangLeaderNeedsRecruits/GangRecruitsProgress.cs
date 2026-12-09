using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// Counts the recruits a hand-in took on the server, and sends the server's recruit count to the quest's owner.
/// </summary>
internal interface IGangRecruitsProgress
{
    void Count(Quest quest, IEnumerable<TroopRosterElement> left);

    void Send(Quest quest);
}

internal class GangRecruitsProgress : IGangRecruitsProgress
{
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

    public void Count(Quest quest, IEnumerable<TroopRosterElement> left)
    {
        foreach (var element in left)
        {
            if (element.Number <= 0)
            {
                continue;
            }

            quest._rewardGold += quest.RewardForEachRecruit(element.Character) * element.Number;
            quest._deliveredRecruitCount += element.Number;
        }

        quest._playerReachedRequestedAmount = quest._deliveredRecruitCount >= quest._requestedRecruitCount;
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
