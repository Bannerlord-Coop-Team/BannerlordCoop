using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Captures an issue and the last recorded completion sequence before vanilla dispatches quest completion.</summary>
public readonly struct QuestCompletionDispatchSnapshot
{
    public IssueBase Issue { get; }
    public int Sequence { get; }

    public QuestCompletionDispatchSnapshot(IssueBase issue, int sequence)
    {
        Issue = issue;
        Sequence = sequence;
    }
}
