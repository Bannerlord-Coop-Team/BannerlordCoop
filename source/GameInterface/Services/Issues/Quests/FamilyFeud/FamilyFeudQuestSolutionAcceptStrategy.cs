using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Supply the same culprit at acceptance and retire him from his current party on dismissal.</summary>
internal sealed class FamilyFeudQuestSolutionAcceptStrategy : IQuestHeroAcceptStrategy
{
    private readonly IQuestHeroCleanup cleanup;

    public FamilyFeudQuestSolutionAcceptStrategy(IQuestHeroCleanup cleanup) => this.cleanup = cleanup;

    public Hero[] GetCreatedHeroes(QuestBase quest) => new[] { ((Quest)quest)._culprit };

    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured) { }

    public void RemoveCreatedHeroes(QuestBase quest)
    {
        // The owner may already be gone. Use the saved companion's actual clan and party.
        var culprit = ((Quest)quest)._culprit;
        if (culprit.IsPrisoner) EndCaptivityAction.ApplyByEscape(culprit, null, showNotification: false);
        if (culprit.CompanionOf != null) RemoveCompanionAction.ApplyAfterQuest(culprit.CompanionOf, culprit);
        if (culprit.IsAlive) culprit.Clan = null;
        cleanup.Remove(GetCreatedHeroes(quest));
    }
}
