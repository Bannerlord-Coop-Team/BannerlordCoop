using Common.Messaging;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Visibility;

/// <summary>Published on the server after the issue manager's daily tick, for quests that send their state then.</summary>
public readonly struct IssueManagerDailyTicked : IEvent
{
    public readonly IssueManager IssueManager;

    public IssueManagerDailyTicked(IssueManager issueManager)
    {
        IssueManager = issueManager;
    }
}
