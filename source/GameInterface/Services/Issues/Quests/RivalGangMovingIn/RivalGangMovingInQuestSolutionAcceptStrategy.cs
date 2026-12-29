using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.IO;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Keeps both deadlines on the accepting player's clock.</summary>
internal sealed class RivalGangMovingInQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    // Publicizer leaves these constructor fields readonly.
    private static readonly FieldInfo Preparation = AccessTools.Field(typeof(Quest), nameof(Quest._preparationCompletionTime));
    private static readonly FieldInfo Timeout = AccessTools.Field(typeof(Quest), nameof(Quest._questTimeoutTime));

    public byte[] Capture(IssueBase issue)
    {
        if (!(issue.IssueQuest is Quest quest)) return Array.Empty<byte>();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(quest._preparationCompletionTime.NumTicks);
        writer.Write(quest._questTimeoutTime.NumTicks);
        return stream.ToArray();
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (!(issue.IssueQuest is Quest quest) || captured?.Length != 2 * sizeof(long)) return;
        using var reader = new BinaryReader(new MemoryStream(captured));
        Preparation.SetValue(quest, new CampaignTime(reader.ReadInt64()));
        var timeout = new CampaignTime(reader.ReadInt64());
        Timeout.SetValue(quest, timeout);
        quest.QuestDueTime = timeout;
    }
}
