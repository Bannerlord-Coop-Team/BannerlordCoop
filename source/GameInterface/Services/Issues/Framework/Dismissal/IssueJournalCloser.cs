using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.UI.Notifications;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Updates and closes an issue's journal archive when the server ends the issue outside vanilla's normal completion path.</summary>
internal class IssueJournalCloser : IIssueJournalCloser
{
    private const string ReturnedTroopsText = "{=V5Za6d4h}Your troops have returned from their mission.";

    private readonly IIssueOwnerResolver ownerResolver;

    public IssueJournalCloser(IIssueOwnerResolver ownerResolver)
    {
        this.ownerResolver = ownerResolver;
    }

    public void AddTroopsReturnedLog(IssueBase issue)
    {
        if (!issue.JournalEntries.Any(log => log.LogText?.Value == ReturnedTroopsText))
            issue.AddLog(new JournalLog(CampaignTime.Now, new TextObject(ReturnedTroopsText)));
    }

    public void SendCancel(IssueBase issue) =>
        CampaignEventDispatcher.Instance.OnIssueUpdated(issue, IssueBase.IssueUpdateDetails.IssueCancel, Hero.MainHero);

    public void CloseJournal(IssueBase issue, IssueBase.IssueUpdateDetails ending)
    {
        var archive = FindLastJournal(issue);
        if (archive == null || archive.IsEnded()) return;

        archive.Update(archive.GetEntries().Union(issue.JournalEntries).ToMBList(), ending);
    }

    public void CancelOwnerJournal(IssueBase issue, bool atStartup)
    {
        var archive = FindLastJournal(issue);
        // A journal row vanilla already ended before its ending threw keeps that ending, a cancel would overwrite it
        if (archive != null && archive.IsEnded()) return;

        var quest = issue.IssueQuest;
        // Player registrations may not have loaded yet. Only close rows the save attributes to a player.
        if (atStartup && archive != null)
        {
            if (archive is not PlayerJournalLogEntry saved || string.IsNullOrEmpty(saved.OwnerControllerId)) return;

            var entries = saved.GetEntries().Union(issue.JournalEntries).ToMBList();
            if (quest?.IsOngoing == true) saved.Update(entries, QuestBase.QuestCompleteDetails.Cancel);
            saved.Update(entries, IssueBase.IssueUpdateDetails.IssueCancel);
            return;
        }

        var journals = Campaign.Current.GetCampaignBehavior<JournalLogsCampaignBehavior>();
        if (journals == null || !ownerResolver.TryResolveOwnerHero(issue, out var owner)) return;

        // IssueFinalized detaches the issue without raising vanilla's journal completion callback, so the cancel is written here
        using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
        {
            if (quest != null && quest.IsOngoing)
                journals.OnQuestCompleted(quest, QuestBase.QuestCompleteDetails.Cancel);
            // IsEnded reads the issue's status before the quest's, so the row needs the issue cancel too
            journals.OnIssueUpdated(issue, IssueBase.IssueUpdateDetails.IssueCancel, owner);
        }
    }

    public void DropUnfinishedJournal(IssueBase issue) =>
        Campaign.Current.LogEntryHistory._logs.RemoveAll(
            entry => entry is JournalLogEntry journal && journal.IsRelatedTo(issue) && !journal.IsEnded());

    private static JournalLogEntry FindLastJournal(IssueBase issue) =>
        Campaign.Current.LogEntryHistory.FindLastGameActionLog<JournalLogEntry>(entry => entry.IsRelatedTo(issue));
}
