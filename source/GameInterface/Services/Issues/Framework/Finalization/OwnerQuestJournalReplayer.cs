using Common.Logging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Finalization;

/// <summary>Replays server journal updates for the quest owner.</summary>
internal sealed class OwnerQuestJournalReplayer : IOwnerQuestJournalReplayer
{
    private static readonly ILogger Logger = LogManager.GetLogger<OwnerQuestJournalReplayer>();
    private readonly ITextObjectComparer textComparer;

    public OwnerQuestJournalReplayer(ITextObjectComparer textComparer)
    {
        this.textComparer = textComparer;
    }

    /// <inheritdoc />
    public void Replace(QuestBase quest, IssueJournalEntry[] entries, Action restoreQuestState = null)
    {
        Replace(quest, (entries ?? Array.Empty<IssueJournalEntry>()).Select(entry => entry.ToJournalLog()).ToArray(), restoreQuestState);
    }

    /// <inheritdoc />
    public void Replace(QuestBase quest, IReadOnlyList<JournalLog> logs, Action restoreQuestState = null)
    {
        using var allowed = new AllowedThread();
        using var replay = new QuestJournalReplay();
        quest._journalEntries.Clear();
        quest._journalEntries.AddRange(logs);
        restoreQuestState?.Invoke();
        CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
    }

    /// <inheritdoc />
    public void Merge(QuestBase quest, string issueId, IssueJournalEntry[] entries)
    {
        using var allowed = new AllowedThread();
        using var replay = new QuestJournalReplay();
        var remaining = quest.JournalEntries.ToList();
        foreach (var log in entries ?? Array.Empty<IssueJournalEntry>())
        {
            var matches = remaining.Where(existing =>
                existing.Type == log.Type && existing.Range == log.Range &&
                textComparer.SameText(existing.LogText, log.Text) && textComparer.SameText(existing.TaskName, log.TaskName)).ToArray();
            if (matches.Length == 0)
                matches = remaining.Where(existing =>
                    existing.Type == log.Type && existing.Range == log.Range &&
                    textComparer.SameKey(existing.LogText, log.Text) && textComparer.SameKey(existing.TaskName, log.TaskName)).ToArray();
            var existing = matches.FirstOrDefault(entry => entry.LogTime.NumTicks == log.Time.NumTicks);
            if (existing == null && matches.Length == 1) existing = matches[0];
            if (existing == null && matches.Length > 0)
            {
                Logger.Warning("Ambiguous specialized journal row for {issue}; using journal order", issueId);
                existing = matches[0];
            }
            if (existing != null)
            {
                existing.UpdateCurrentProgress(Math.Max(existing.CurrentProgress, log.Progress));
                remaining.Remove(existing);
            }
            else if (matches.Length == 0)
            {
                quest._journalEntries.Add(log.ToJournalLog());
            }
        }
        CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
    }
}
