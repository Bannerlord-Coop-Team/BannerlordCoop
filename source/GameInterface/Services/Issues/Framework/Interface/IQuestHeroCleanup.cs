using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Retires temporary heroes even when no owner can run the quest's outcome.</summary>
internal interface IQuestHeroCleanup
{
    void Dismiss(IssueBase issue);
    void Remove(IEnumerable<Hero> heroes);
}
