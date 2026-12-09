using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// Makes the vanilla alternative solution hero of one issue return the companion a player picked,
/// so the server scales the required troops by it before the sent troops are applied.
/// </summary>
internal class AlternativeSolutionHeroOverride : IAlternativeSolutionHeroOverride
{
    private IssueBase currentIssue;
    private Hero currentHero;

    public IDisposable Begin(IssueBase issue, Hero hero)
    {
        var scope = new OverrideScope(this, currentIssue, currentHero);
        currentIssue = issue;
        currentHero = hero;
        return scope;
    }

    public bool TryGet(IssueBase issue, out Hero hero)
    {
        if (currentIssue == null || currentIssue != issue)
        {
            hero = null;
            return false;
        }

        hero = currentHero;
        return true;
    }

    private sealed class OverrideScope : IDisposable
    {
        private readonly AlternativeSolutionHeroOverride owner;
        private readonly IssueBase previousIssue;
        private readonly Hero previousHero;

        public OverrideScope(AlternativeSolutionHeroOverride owner, IssueBase previousIssue, Hero previousHero)
        {
            this.owner = owner;
            this.previousIssue = previousIssue;
            this.previousHero = previousHero;
        }

        public void Dispose()
        {
            owner.currentIssue = previousIssue;
            owner.currentHero = previousHero;
        }
    }
}
