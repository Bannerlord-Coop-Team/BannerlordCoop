using Common;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal sealed class TutorJournalHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IObjectManager objects;
    private readonly IIssueConversationGuard conversationGuard;

    public TutorJournalHandler(IMessageBroker broker, IObjectManager objects, IIssueConversationGuard conversationGuard)
    {
        this.broker = broker;
        this.objects = objects;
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
            GameThread.RunSafe(() => TaleWorlds.Core.MBInformationManager.AddQuickInformation(payload.What.Message), context: nameof(TutorJournalHandler));
    }

    private void Handle(MessagePayload<NetworkTutorJournal> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!objects.TryGetObjectWithLogging<Hero>(data.GiverId, out var giver) ||
                giver.Issue?.StringId != data.IssueId || giver.Issue.IssueQuest is not Quest quest || !quest.IsOngoing) return;

            using var allowed = new AllowedThread();
            using var replay = new QuestJournalReplay();
            quest._firstConversationInitialized = data.FirstConversation;
            quest._questCompletedStartConversation = data.Ready;
            quest._showQuestFailedConversation = data.Failed;
            quest._journalEntries.Clear();
            foreach (var entry in data.Entries ?? Array.Empty<IssueJournalEntry>())
                quest._journalEntries.Add(entry.ToJournalLog());
            quest._startQuestLog = quest._journalEntries.FirstOrDefault();
            CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
        }, data.GiverId), context: nameof(TutorJournalHandler));
    }
}
