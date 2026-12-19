using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

public interface IAlternativeSolutionHeroOverride
{
    // Makes the issue's alternative solution hero read as the given hero until the scope is disposed
    IDisposable Enter(IssueBase issue, Hero hero);

    // The overridden hero, only for the issue the active scope was opened for
    bool TryGet(IssueBase issue, out Hero hero);
}
