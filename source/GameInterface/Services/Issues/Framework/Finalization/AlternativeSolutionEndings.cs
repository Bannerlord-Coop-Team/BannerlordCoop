using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Finalization;

/// <summary>Which issue updates end a sent troops solution, shared by the server ending and the owner's journal replay.</summary>
internal static class AlternativeSolutionEndings
{
    internal static bool IsTroopEnding(IssueBase.IssueUpdateDetails ending) =>
        ending == IssueBase.IssueUpdateDetails.SentTroopsFinishedQuest ||
        ending == IssueBase.IssueUpdateDetails.SentTroopsFailedQuest ||
        ending == IssueBase.IssueUpdateDetails.IssueCancel;
}
