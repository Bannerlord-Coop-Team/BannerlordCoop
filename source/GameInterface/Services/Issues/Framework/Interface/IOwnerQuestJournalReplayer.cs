using GameInterface.Services.Issues.Framework.Finalization;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Applies the owner's journal from a server snapshot without echoing the update back.</summary>
internal interface IOwnerQuestJournalReplayer
{
    /// <inheritdoc cref="Replace(QuestBase, IEnumerable{JournalLog}, Action)" />
    void Replace(QuestBase quest, IssueJournalEntry[] entries, Action restoreQuestState = null);

    /// <summary>
    /// Runs <paramref name="restoreQuestState"/> inside AllowedThread and QuestJournalReplay
    /// after replacing the rows and before notifying OnQuestLogAdded.
    /// </summary>
    void Replace(QuestBase quest, IEnumerable<JournalLog> logs, Action restoreQuestState = null);

    void Merge(QuestBase quest, string issueId, IssueJournalEntry[] entries);
}
