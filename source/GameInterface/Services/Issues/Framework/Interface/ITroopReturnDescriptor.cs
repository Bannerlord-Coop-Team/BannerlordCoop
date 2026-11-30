using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>A quest descriptor whose server troop return replaces vanilla's <c>IssueManager.TryToMakeTroopsReturn</c>.</summary>
public interface ITroopReturnDescriptor
{
    // Prepares the companions and returns the destination, or null when the owner has no party.
    MobileParty PrepareTroopReturn(IssueBase issue);
}
