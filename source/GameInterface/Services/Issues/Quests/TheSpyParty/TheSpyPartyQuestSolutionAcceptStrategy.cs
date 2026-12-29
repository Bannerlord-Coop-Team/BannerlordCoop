using GameInterface.Services.Issues.Framework.Interface;
using System.IO;
using TaleWorlds.CampaignSystem.Issues;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>The owner's constructor picks the spy. The difficulty override gives both copies the same suspect list.</summary>
internal sealed class TheSpyPartyQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue)
    {
        var quest = (Quest)issue.IssueQuest;
        return new[] { checked((byte)quest._suspectList.IndexOf(quest._selectedSpy)) };
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (issue.IssueQuest is not Quest quest) return;
        if (captured?.Length != 1 || captured[0] >= quest._suspectList.Count)
            throw new InvalidDataException("Missing spy in the accepted quest.");
        quest._selectedSpy = quest._suspectList[captured[0]];
    }
}
