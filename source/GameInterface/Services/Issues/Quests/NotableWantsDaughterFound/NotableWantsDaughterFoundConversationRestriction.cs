using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Locations.Conversations.Handlers;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Only the player searching for the pair can start their village dialogue.</summary>
internal sealed class NotableWantsDaughterFoundConversationRestriction : ILocationConversationRestriction
{
    private readonly IIssueOwnerResolver owners;

    public NotableWantsDaughterFoundConversationRestriction(IIssueOwnerResolver owners) => this.owners = owners;

    // A visitor who was already connected when the quest started has no local quest to check.
    public bool Allows(Hero target, string controllerId)
    {
        if (!target.HiddenInEncyclopedia) return true;
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest quest && (quest._daughterHero == target || quest._rogueHero == target))
                return owners.TryGetOwnerControllerId(issue, out var owner) && owner == controllerId;
        }
        return true;
    }
}
