using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>
/// An accept strategy that can refuse a player on the server, before the issue is taken and its quest started.
/// </summary>
public interface IQuestSolutionAcceptPrecondition
{
    bool CanAccept(IssueBase issue, Hero playerHero);
}
