using GameInterface.Services.Issues.Framework.Interface;
using System;
using System.IO;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

/// <summary>
/// Copies the owner's prisoner counts to the server's quest. The maximum is rolled at random in the quest
/// constructor, so each machine would pick its own.
/// </summary>
internal class LandLordNeedsManualLaborersQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    private const int CapturedLength = 2 * sizeof(int);

    public byte[] Capture(IssueBase issue)
    {
        if (!(issue.IssueQuest is Quest quest)) return Array.Empty<byte>();

        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(quest._requestedPrisonerCount);
            writer.Write(quest._maximumPrisonerCount);
            writer.Flush();
            return stream.ToArray();
        }
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (!(issue.IssueQuest is Quest quest) || captured == null || captured.Length < CapturedLength) return;

        using (var reader = new BinaryReader(new MemoryStream(captured)))
        {
            quest._requestedPrisonerCount = reader.ReadInt32();
            quest._maximumPrisonerCount = reader.ReadInt32();
        }
    }
}
