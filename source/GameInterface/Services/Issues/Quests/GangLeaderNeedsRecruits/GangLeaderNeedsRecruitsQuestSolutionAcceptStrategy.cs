using GameInterface.Services.Issues.Framework.Interface;
using System;
using System.IO;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// The requested recruit count comes from the per machine difficulty and the due time from each machine's clock, so
/// the accepting client's values are forced onto every copy of the quest.
/// </summary>
internal class GangLeaderNeedsRecruitsQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue)
    {
        if (!(issue.IssueQuest is Quest quest))
        {
            return Array.Empty<byte>();
        }

        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(quest._requestedRecruitCount);
            writer.Write(quest.QuestDueTime.NumTicks);
            writer.Flush();
            return stream.ToArray();
        }
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (!(issue.IssueQuest is Quest quest) || captured == null || captured.Length == 0)
        {
            return;
        }

        using (var stream = new MemoryStream(captured))
        using (var reader = new BinaryReader(stream))
        {
            quest._requestedRecruitCount = reader.ReadInt32();
            quest.QuestDueTime = new CampaignTime(reader.ReadInt64());
        }
    }
}
