using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Registries;

/// <summary>What one started ending of an issue already did, see <see cref="IssueEndingClaimRegistry"/>.</summary>
public sealed class IssueEndingClaim
{
    // The first troop ending published for the owner, which the owner's journal row keeps
    public IssueBase.IssueUpdateDetails? SentEnding { get; internal set; }

    public TroopReturnState ReturnState { get; internal set; }
}

/// <summary>How far the troop return got before a possibly throwing game callback.</summary>
public enum TroopReturnState
{
    NotStarted,
    // Companion activation started before the roster transfer.
    Activating,
    // The transfer started or vanilla queued it, so recovery must not add the same troops again.
    Handled,
}
