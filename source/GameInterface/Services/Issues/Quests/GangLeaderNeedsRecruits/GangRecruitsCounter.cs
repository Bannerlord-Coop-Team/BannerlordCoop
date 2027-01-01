using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Roster;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Counts the recruits a hand-in took into the gang leader's quest on the server.</summary>
internal interface IGangRecruitsCounter
{
    void Count(Quest quest, IEnumerable<TroopRosterElement> left);
}

/// <summary>Adds each recruit a hand-in took to the quest's delivered count and reward.</summary>
internal class GangRecruitsCounter : IGangRecruitsCounter
{
    public void Count(Quest quest, IEnumerable<TroopRosterElement> left)
    {
        foreach (var element in left)
        {
            // The delta is the gang leader's side, so only positive entries are recruits handed over
            if (element.Number <= 0)
            {
                continue;
            }

            quest._rewardGold += quest.RewardForEachRecruit(element.Character) * element.Number;
            quest._deliveredRecruitCount += element.Number;
        }

        quest._playerReachedRequestedAmount = quest._deliveredRecruitCount >= quest._requestedRecruitCount;
    }
}
