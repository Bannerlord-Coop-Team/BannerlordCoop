using Common.Logging;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Party;

/// <summary>
/// Marks the next party screen commit on this client as a hand-in for an issue, so the server can tell which issue
/// the troops that left the party went to.
/// </summary>
public interface IPartyCommitHandIn
{
    void Set(IssueBase issue);

    bool TryTake(out string issueOwnerId, out string issueId);
}

/// <summary>
/// Holds the issue a presentation done delegate handed troops to until the commit that follows takes it.
/// </summary>
internal class PartyCommitHandIn : IPartyCommitHandIn
{
    private static readonly ILogger Logger = LogManager.GetLogger<PartyCommitHandIn>();

    private readonly IObjectManager objectManager;
    private string issueOwnerId;
    private string issueId;

    public PartyCommitHandIn(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public void Set(IssueBase issue)
    {
        issueOwnerId = null;
        issueId = null;
        if (issue == null)
        {
            Logger.Warning("Found no issue for the hand-in, the party screen commit will not carry one");
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out issueOwnerId))
        {
            return;
        }

        issueId = issue.StringId;
    }

    public bool TryTake(out string issueOwnerId, out string issueId)
    {
        issueOwnerId = this.issueOwnerId;
        issueId = this.issueId;
        this.issueOwnerId = null;
        this.issueId = null;
        return issueId != null;
    }
}
