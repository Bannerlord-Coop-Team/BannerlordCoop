using GameInterface.Services.Issues.Framework.Finalization;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Interface;

internal interface IOwnerQuestJournalReplayer
{
    void Replace(QuestBase quest, IssueJournalEntry[] entries, Action restoreQuestState = null);
    void Replace(QuestBase quest, IEnumerable<JournalLog> logs, Action restoreQuestState);
}
