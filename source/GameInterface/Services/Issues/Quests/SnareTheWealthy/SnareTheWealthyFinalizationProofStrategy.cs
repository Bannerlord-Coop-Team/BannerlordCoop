using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Vanilla endings, including the four betrayals with different consequences.</summary>
internal enum SnareTheWealthyBranch : byte
{
    None,
    RobbedCaravan,
    LostEscort,
    SavedCaravan,
    TookEverything,
    LostWithGang,
    LostWithCaravan,
    LostAgainstBoth,
}

/// <summary>Server events decide every ending. Ignore late branch requests from the owner.</summary>
internal class SnareTheWealthyFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<SnareTheWealthyFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest)) return false;
        Logger.Warning("Skipping late Snare the Wealthy branch {Branch} for {QuestId}", proof, quest.StringId);
        return true;
    }
}
