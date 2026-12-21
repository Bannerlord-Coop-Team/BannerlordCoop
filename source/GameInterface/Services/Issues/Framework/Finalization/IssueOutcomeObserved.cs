using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Finalization;

/// <summary>
/// Local event published on the server after vanilla finished an issue.
/// </summary>
public readonly struct IssueOutcomeObserved : IEvent
{
    public readonly IssueBase Issue;
    public readonly IssueOutcome Outcome;
    public readonly string IssueOwnerId;

    public IssueOutcomeObserved(IssueBase issue, IssueOutcome outcome, string issueOwnerId = null)
    {
        Issue = issue;
        Outcome = outcome;
        IssueOwnerId = issueOwnerId;
    }
}
