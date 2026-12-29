using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Locations.Conversations.Handlers;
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
internal sealed class NotableWantsDaughterFoundQuestSolutionAcceptStrategy : IQuestHeroAcceptStrategy, ILocationConversationRestriction
{
    // Publicizer keeps the constructor's readonly modifier.
    private static readonly FieldInfo TargetVillage = AccessTools.Field(typeof(Quest), nameof(Quest._targetVillage));
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;

    public NotableWantsDaughterFoundQuestSolutionAcceptStrategy(IObjectManager objects, IIssueOwnerResolver owners)
    {
        this.objects = objects;
        this.owners = owners;
    }

    // A visitor who was already connected when the quest started has no local quest to check.
    public bool Allows(Hero target, string controllerId)
    {
        if (!target.HiddenInEncyclopedia) return true;
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest quest && (quest._daughterHero == target || quest._rogueHero == target))
                return owners.TryGetOwnerControllerId(issue, out var owner) && owner == controllerId;
        }
        return true;
    }

    public Hero[] GetCreatedHeroes(QuestBase quest)
    {
        var search = (Quest)quest;
        return new[] { search._daughterHero, search._rogueHero };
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
