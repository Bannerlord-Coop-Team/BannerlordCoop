using GameInterface.Services.Issues.Framework.Interface;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// Tells the board game rewards which bets belong to the land deed quest.
/// </summary>
internal interface IRuralNotableInnAndOutStake
{
    /// <summary>
    /// Whether the player may bet this amount because they are playing the Game Host for the deed.
    /// </summary>
    bool Covers(int betAmount, Hero playerHero);
}

/// <inheritdoc cref="IRuralNotableInnAndOutStake"/>
internal class RuralNotableInnAndOutStake : IRuralNotableInnAndOutStake
{
    // Literals in vanilla's StartBoardGame and PlayerPaid1000QuestSuccess
    public const int Amount = 1000;

    private readonly IIssueOwnerResolver ownerResolver;

    public RuralNotableInnAndOutStake(IIssueOwnerResolver ownerResolver)
    {
        this.ownerResolver = ownerResolver;
    }

    public bool Covers(int betAmount, Hero playerHero)
    {
        return betAmount == Amount && Campaign.Current.IssueManager.Issues.Values.Any(issue =>
            issue.IssueQuest is Quest quest &&
            quest.IsOngoing &&
            playerHero.PartyBelongedTo?.CurrentSettlement == quest._targetSettlement &&
            ownerResolver.TryResolveOwnerHero(issue, out var ownerHero) &&
            ownerHero == playerHero);
    }
}
