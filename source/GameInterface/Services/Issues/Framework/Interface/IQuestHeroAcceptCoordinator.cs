using GameInterface.Services.Issues.Framework.AcceptCoordination;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Holds the owner's offer until the server identifies the heroes to replay.</summary>
internal interface IQuestHeroAcceptCoordinator
{
    void Request(IssueBase issue, string giverId);
    void Abandon();
    bool ConsumeAbandoned(string giverId, string issueId);
    bool TryReject(string giverId, string issueId);
    void CancelMissingOffer(string giverId, string issueId);
    void StartWithServerHeroes(IssueBase issue, IQuestHeroAcceptStrategy strategy, NetworkQuestSolutionAccepted data);
    bool TryTakeQuestHero(out Hero hero);
}
