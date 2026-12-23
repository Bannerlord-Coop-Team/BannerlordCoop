using Common;
using Coop.Api.Messaging;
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
    private readonly IOwnerQuestJournalReplayer journalReplayer;

    public TutorProgressHandler(
        IMessageBroker broker,
        IIssueResolver issueResolver,
        IIssueConversationGuard conversationGuard,
        IOwnerQuestJournalReplayer journalReplayer)
    {
        this.broker = broker;
        this.issueResolver = issueResolver;
        this.conversationGuard = conversationGuard;
        this.journalReplayer = journalReplayer;
        broker.Subscribe<NetworkTutorJournal>(Handle);
        broker.Subscribe<NetworkTutorReward>(HandleReward);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkTutorJournal>(Handle);
        broker.Unsubscribe<NetworkTutorReward>(HandleReward);
    }

    private void HandleReward(MessagePayload<NetworkTutorReward> payload) =>
        GameThread.RunSafe(() => TaleWorlds.Core.MBInformationManager.AddQuickInformation(payload.What.Message), context: nameof(TutorProgressHandler));

    private void Handle(MessagePayload<NetworkTutorJournal> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() => Apply(data), data.GiverId),
            context: nameof(TutorProgressHandler));
    }

    private void Apply(NetworkTutorJournal data)
    {
        if (!issueResolver.TryResolve(data.GiverId, data.IssueId, out _, out var issue, out _) ||
            issue.IssueQuest is not Quest quest || !quest.IsOngoing) return;

        journalReplayer.Replace(quest, data.Entries, () =>
        {
            quest._firstConversationInitialized = data.FirstConversation;
            quest._questCompletedStartConversation = data.Ready;
            quest._showQuestFailedConversation = data.Failed;
            quest._startQuestLog = quest._journalEntries.FirstOrDefault(entry => entry.Type == LogType.Discreate);
        });
    }
}
