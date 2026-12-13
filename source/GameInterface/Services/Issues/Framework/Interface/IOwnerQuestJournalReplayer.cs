using GameInterface.Services.Issues.Framework.Finalization;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Applies the owner's journal from a server snapshot without echoing the update back.</summary>
internal interface IOwnerQuestJournalReplayer
{
    /// <inheritdoc cref="Replace(QuestBase, IReadOnlyList{JournalLog}, Action)" />
    void Replace(QuestBase quest, IssueJournalEntry[] entries, Action restoreQuestState = null);

    /// <summary>
    /// Replaces the journal with the supplied log instances. Runs the restore callback
    /// inside AllowedThread and QuestJournalReplay before notifying OnQuestLogAdded.
    /// </summary>
    void Replace(QuestBase quest, IReadOnlyList<JournalLog> logs, Action restoreQuestState = null);

    /// <summary>Keeps existing rows, advances matched rows, and appends unmatched rows.</summary>
    /// <remarks><paramref name="issueId"/> identifies the issue in ambiguous-match warnings.</remarks>
    void Merge(QuestBase quest, string issueId, IssueJournalEntry[] entries);
}
