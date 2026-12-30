using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Updates and cleans up an issue's journal rows when the server ends the issue outside vanilla's flow.</summary>
public interface IIssueJournalCloser
{
    // Adds vanilla's troops returned line unless the issue already has it
    void AddTroopsReturnedLog(IssueBase issue);

    // Vanilla's cancel update as the main hero, which ends the owner's open journal row and sends it to the owner's client
    void SendCancel(IssueBase issue);

    // Ends the issue's open journal row with its own lines, the issue's lines and the given ending
    void CloseJournal(IssueBase issue, IssueBase.IssueUpdateDetails ending);

    // Writes vanilla's cancel entries to the owner's open journal row before finalizing a quest whose player is gone
    void CancelOwnerJournal(IssueBase issue);

    // Drops the issue's unfinished journal rows, ended history stays
    void DropUnfinishedJournal(IssueBase issue);
}
