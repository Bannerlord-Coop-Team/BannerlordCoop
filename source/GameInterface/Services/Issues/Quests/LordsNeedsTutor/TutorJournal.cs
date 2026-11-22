using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using ProtoBuf;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ITutorJournal
{
    void Send(Quest quest);
    void NotifyReward(TextObject message);
}

internal sealed class TutorJournal : ITutorJournal
{
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager players;
    private readonly INetwork network;

    public TutorJournal(IObjectManager objects, IIssueOwnerResolver ownerResolver, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.ownerResolver = ownerResolver;
        this.players = players;
        this.network = network;
    }

    public void NotifyReward(TextObject message)
    {
        if (ModInformation.IsClient || !objects.TryGetId(Hero.MainHero, out var heroId)) return;
        var player = players.Players.FirstOrDefault(candidate => candidate.HeroId == heroId);
        if (player != null && players.TryGetPeer(player.ControllerId, out var peer))
            network.Send(peer, new NetworkTutorReward(message));
    }

    public void Send(Quest quest)
    {
        if (ModInformation.IsClient || quest._startQuestLog == null) return;
        var issue = TaleWorlds.CampaignSystem.Issues.IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetId(quest.QuestGiver, out var giverId)) return;
        if (!ownerResolver.TryGetOwnerControllerId(issue, out var controller))
        {
            var owner = quest._youngHero.CompanionOf?.Leader;
            if (owner == null || !objects.TryGetId(owner, out var ownerId)) return;
            controller = players.Players.FirstOrDefault(player => player.HeroId == ownerId)?.ControllerId;
            if (controller == null) return;
        }
        if (!players.TryGetPeer(controller, out var peer)) return;
        network.Send(peer, new NetworkTutorJournal(giverId, issue.StringId,
            quest._firstConversationInitialized, quest._questCompletedStartConversation, quest._showQuestFailedConversation,
            quest.JournalEntries.Select(entry => new IssueJournalEntry(entry)).ToArray()));
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkTutorJournal : ICommand
{
    [ProtoMember(1)] public readonly string GiverId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly bool FirstConversation;
    [ProtoMember(4)] public readonly bool Ready;
    [ProtoMember(5)] public readonly bool Failed;
    [ProtoMember(6)] public readonly IssueJournalEntry[] Entries;

    public NetworkTutorJournal(string giverId, string issueId, bool firstConversation, bool ready, bool failed,
        IssueJournalEntry[] entries)
    {
        GiverId = giverId;
        IssueId = issueId;
        FirstConversation = firstConversation;
        Ready = ready;
        Failed = failed;
        Entries = entries;
    }
}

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

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkTutorReward : ICommand
{
    [ProtoMember(1)] public readonly TextObject Message;

    public NetworkTutorReward(TextObject message) => Message = message;
}
