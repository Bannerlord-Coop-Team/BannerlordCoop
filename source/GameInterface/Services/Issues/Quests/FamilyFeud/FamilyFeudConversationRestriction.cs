using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Locations.Conversations.Handlers;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Reserve the culprit for the quest owner until pickup.</summary>
internal sealed class FamilyFeudConversationRestriction : ILocationConversationRestriction
{
    private readonly IIssueOwnerResolver owners;

    public FamilyFeudConversationRestriction(IIssueOwnerResolver owners) => this.owners = owners;

    public bool Allows(Hero target, string controllerId)
    {
        // Until pickup, the ordinary wanderer dialogue would let a visitor hire the culprit.
        if (!target.IsWanderer) return true;
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest quest && !quest._culpritJoinedPlayerParty && quest._culprit == target)
                return owners.TryGetOwnerControllerId(issue, out var owner) && owner == controllerId;
        }
        return true;
    }
}
