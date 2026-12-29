using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Coordinates the owner's pending accept, constructor replay and queued endings.</summary>
internal interface IQuestSolutionAcceptCoordinator
{
    bool TryTakeQuestHero(out Hero hero);
    void RunWhenAccepted(IssueBase issue, Action request);
}
