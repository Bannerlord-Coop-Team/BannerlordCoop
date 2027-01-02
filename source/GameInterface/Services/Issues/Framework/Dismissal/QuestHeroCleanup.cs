using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Dismissal skips the quest outcome. A disabled quest registry also skips all quest patches.</summary>
internal sealed class QuestHeroCleanup : IQuestHeroCleanup
{
    private static readonly ILogger Logger = LogManager.GetLogger<QuestHeroCleanup>();
    private readonly Lazy<IEnumerable<IQuestTypeDescriptor>> descriptors;

    // The strategies themselves use Remove, so only resolve them on dismissal.
    public QuestHeroCleanup(Lazy<IEnumerable<IQuestTypeDescriptor>> descriptors) => this.descriptors = descriptors;

    public void Dismiss(IssueBase issue)
    {
        var quest = issue.IssueQuest;
        if (quest?.IsOngoing != true) return;

        var descriptor = descriptors.Value.FirstOrDefault(candidate => candidate.IssueType == issue.GetType());
        if (descriptor?.QuestSolutionAcceptStrategy is not IQuestHeroAcceptStrategy strategy) return;

        // Companion removal can fire a failure listener on a still-running quest.
        quest._questState = QuestBase.QuestStates.Finalized;
        try
        {
            strategy.RemoveCreatedHeroes(quest);
            quest.ClearRelatedFields();
            quest.AfterFinalize();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Cleaning up the dismissed quest of {issue} failed", issue.StringId);
        }
    }

    public void Remove(IEnumerable<Hero> heroes)
    {
        foreach (var hero in heroes)
        {
            if (hero?.IsAlive != true) continue;
            try
            {
                KillCharacterAction.ApplyByRemove(hero);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Removing quest hero {hero} failed", hero.StringId);
            }
        }
    }
}
