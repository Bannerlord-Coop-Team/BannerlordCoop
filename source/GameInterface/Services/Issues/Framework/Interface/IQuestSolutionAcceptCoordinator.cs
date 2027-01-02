using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Coordinates the owner's pending accept and queued endings.</summary>
internal interface IQuestSolutionAcceptCoordinator
{
    void RunWhenAccepted(IssueBase issue, Action request);
}
