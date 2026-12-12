using Common.Util;
using GameInterface.Services.Issues.Framework.Interface;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Finalization;

/// <summary>Replaces the owner's journal from a server snapshot without echoing the update back.</summary>
internal sealed class OwnerQuestJournalReplayer : IOwnerQuestJournalReplayer
{
    public void Replace(QuestBase quest, IssueJournalEntry[] entries, Action restoreQuestState = null)
    {
        Replace(quest, (entries ?? Array.Empty<IssueJournalEntry>()).Select(entry => entry.ToJournalLog()), restoreQuestState);
    }

    public void Replace(QuestBase quest, IEnumerable<JournalLog> logs, Action restoreQuestState)
    {
        using var allowed = new AllowedThread();
        using var replay = new QuestJournalReplay();
        quest._journalEntries.Clear();
        quest._journalEntries.AddRange(logs);
        // Listeners must see the quest tracking the new rows.
        restoreQuestState?.Invoke();
        CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
    }
}
