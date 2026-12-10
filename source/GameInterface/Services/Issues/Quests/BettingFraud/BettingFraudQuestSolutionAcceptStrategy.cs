using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using System;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.ObjectSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>Carries the thug the server's quest constructor picked with <c>MBRandom</c>.</summary>
internal class BettingFraudQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudQuestSolutionAcceptStrategy>();

    // Publicizer exposes this field but preserves its readonly modifier.
    private static readonly FieldInfo ThugField = AccessTools.Field(typeof(Quest), nameof(Quest._thug));

    public byte[] Capture(IssueBase issue)
    {
        if (!(issue.IssueQuest is Quest quest) || quest._thug == null)
        {
            return Array.Empty<byte>();
        }

        return Encoding.UTF8.GetBytes(quest._thug.StringId);
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (!(issue.IssueQuest is Quest quest) || captured == null || captured.Length == 0)
        {
            return;
        }

        var thugId = Encoding.UTF8.GetString(captured);
        var thug = MBObjectManager.Instance.GetObject<CharacterObject>(thugId);
        if (thug == null)
        {
            Logger.Warning("Found no thug {thugId} for {quest}, keeping the one this machine rolled", thugId, quest.StringId);
            return;
        }

        ThugField.SetValue(quest, thug);
    }
}
