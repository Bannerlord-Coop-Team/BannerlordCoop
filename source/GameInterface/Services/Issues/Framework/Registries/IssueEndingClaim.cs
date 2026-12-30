using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Registries;

/// <summary>What one started ending of an issue already did, see <see cref="IssueEndingClaimRegistry"/>.</summary>
internal sealed class IssueEndingClaim
{
    // The first troop ending published for the owner, which the owner's journal row keeps
    public IssueBase.IssueUpdateDetails? SentEnding { get; set; }

    public TroopReturnState ReturnState { get; set; }
}
