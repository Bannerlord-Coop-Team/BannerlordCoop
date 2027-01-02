using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using System.IO;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Bind the owner's search to the server's pair and the village where they are hiding.</summary>
internal sealed class NotableWantsDaughterFoundQuestSolutionAcceptStrategy : IQuestHeroAcceptStrategy
{
    // Publicizer keeps the constructor's readonly modifier.
    private static readonly FieldInfo TargetVillage = AccessTools.Field(typeof(Quest), nameof(Quest._targetVillage));
    private readonly IObjectManager objects;
    private readonly IQuestHeroCleanup cleanup;

    public NotableWantsDaughterFoundQuestSolutionAcceptStrategy(IObjectManager objects, IQuestHeroCleanup cleanup)
    {
        this.objects = objects;
        this.cleanup = cleanup;
    }

    public Hero[] GetCreatedHeroes(QuestBase quest)
    {
        var search = (Quest)quest;
        return new[] { search._daughterHero, search._rogueHero };
    }

    public void RemoveCreatedHeroes(QuestBase quest)
    {
        var search = (Quest)quest;
        cleanup.Remove(new[] { search._rogueHero, search._daughterHero });
    }

    public byte[] Capture(IssueBase issue)
    {
        var village = ((Quest)issue.IssueQuest)._targetVillage;
        if (village == null || !objects.TryGetIdWithLogging(village.Settlement, out var id))
            throw new InvalidDataException("The daughter's village must be registered");

        return Encoding.UTF8.GetBytes(id);
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (captured == null || !objects.TryGetObjectWithLogging<Settlement>(Encoding.UTF8.GetString(captured), out var settlement) ||
            settlement.Village == null)
            throw new InvalidDataException("Could not resolve the daughter's village");

        TargetVillage.SetValue(issue.IssueQuest, settlement.Village);
    }
}
