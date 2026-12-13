using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Prepares a quest's own troop return, which the framework then marks and moves.</summary>
public interface ITroopReturnStrategy
{
    // Prepares the companions and returns the destination, or null when the owner has no party.
    MobileParty PrepareTroopReturn(IssueBase issue);
}
