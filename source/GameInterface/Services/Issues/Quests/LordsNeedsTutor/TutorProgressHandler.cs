using Common;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal sealed class TutorProgressHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueConversationGuard conversationGuard;

    public TutorProgressHandler(IMessageBroker broker, IIssueResolver issueResolver, IIssueConversationGuard conversationGuard)
    {
        this.broker = broker;
        this.issueResolver = issueResolver;
        this.conversationGuard = conversationGuard;
        broker.Subscribe<NetworkTutorJournal>(Handle);
        broker.Subscribe<NetworkTutorReward>(HandleReward);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkTutorJournal>(Handle);
        broker.Unsubscribe<NetworkTutorReward>(HandleReward);
    }

    private void HandleReward(MessagePayload<NetworkTutorReward> payload)
    {
        if (ModInformation.IsClient)
            GameThread.RunSafe(() => TaleWorlds.Core.MBInformationManager.AddQuickInformation(payload.What.Message), context: nameof(TutorProgressHandler));
    }

    private void Handle(MessagePayload<NetworkTutorJournal> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.GiverId, data.IssueId, out _, out var issue, out _) ||
                issue.IssueQuest is not Quest quest || !quest.IsOngoing) return;

            using var allowed = new AllowedThread();
            using var replay = new QuestJournalReplay();
            quest._firstConversationInitialized = data.FirstConversation;
            quest._questCompletedStartConversation = data.Ready;
            quest._showQuestFailedConversation = data.Failed;
            quest._journalEntries.Clear();
            foreach (var entry in data.Entries ?? Array.Empty<IssueJournalEntry>())
                quest._journalEntries.Add(entry.ToJournalLog());
            quest._startQuestLog = quest._journalEntries.FirstOrDefault(entry => entry.Type == LogType.Discreate);
            CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
        }, data.GiverId), context: nameof(TutorProgressHandler));
    }
}
