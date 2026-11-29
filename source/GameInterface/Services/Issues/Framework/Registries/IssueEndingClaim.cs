using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Registries;

/// <summary>What one started ending of an issue already did, see <see cref="IssueEndingClaimRegistry"/>.</summary>
public sealed class IssueEndingClaim
{
    // The first troop ending published for the owner, which the owner's journal row keeps
    public IssueBase.IssueUpdateDetails? SentEnding { get; internal set; }

    // The return began, including companion activation before the roster transfer.
    public bool ReturnStarted { get; internal set; }

    // The roster transfer began or vanilla queued the return. Recovery must not add the same troops again.
    public bool ReturnHandled { get; internal set; }
}
