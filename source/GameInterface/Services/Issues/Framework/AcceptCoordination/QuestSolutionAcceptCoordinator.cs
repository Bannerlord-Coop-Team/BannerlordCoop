using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.UI.Notifications;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// The first player to accept an issue's quest solution gets it. The server arbitrates and keeps a
/// quest object for the owner's outcomes to run on, other clients only learn that the issue is taken.
/// </summary>
internal class QuestSolutionAcceptCoordinator : IHandler, IQuestSolutionAcceptCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<QuestSolutionAcceptCoordinator>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnershipRegistry ownership;
    private readonly IPlayerManager playerManager;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IIssueConversationTracker conversationTracker;
    private readonly IIssueAcceptPreconditions acceptPreconditions;
    private readonly IQuestJournalOwnerResolver journal;
    private readonly IIssueJournalPeerCache journalPeers;
    private readonly Dictionary<QuestBase, int> acceptingQuests = new();
    private readonly IIssueConversationGuard conversationGuard;
    private readonly ConditionalWeakTable<IssueBase, List<Action>> pendingAccepts = new();
    private (string GiverId, string IssueId, Hero Giver) pendingHeroAccept;
    private Queue<Hero> questHeroes;

    public QuestSolutionAcceptCoordinator(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IIssueResolver issueResolver,
        IIssueOwnershipRegistry ownership,
        IPlayerManager playerManager,
        IControllerIdProvider controllerIdProvider,
        IIssueConversationTracker conversationTracker,
        IIssueAcceptPreconditions acceptPreconditions,
        IQuestJournalOwnerResolver journal,
        IIssueJournalPeerCache journalPeers,
        IIssueConversationGuard conversationGuard)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.ownership = ownership;
        this.playerManager = playerManager;
        this.controllerIdProvider = controllerIdProvider;
        this.conversationTracker = conversationTracker;
        this.acceptPreconditions = acceptPreconditions;
        this.journal = journal;
        this.journalPeers = journalPeers;
        this.conversationGuard = conversationGuard;

        messageBroker.Subscribe<QuestSolutionAcceptTriggered>(Handle_QuestSolutionAcceptTriggered);
        messageBroker.Subscribe<QuestAcceptanceFinished>(Handle_QuestAcceptanceFinished);
        messageBroker.Subscribe<QuestAcceptanceJournalFlushRequested>(Handle_QuestAcceptanceJournalFlushRequested);
        messageBroker.Subscribe<QuestAcceptanceStarted>(Handle_QuestAcceptanceStarted);
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Subscribe<RequestQuestAcceptanceJournal>(Handle_RequestQuestAcceptanceJournal);
        messageBroker.Subscribe<RequestQuestSolutionAccept>(Handle_RequestQuestSolutionAccept);
        messageBroker.Subscribe<NetworkQuestSolutionAccepted>(Handle_NetworkQuestSolutionAccepted);
        messageBroker.Subscribe<NetworkQuestSolutionAcceptRejected>(Handle_NetworkQuestSolutionAcceptRejected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<QuestSolutionAcceptTriggered>(Handle_QuestSolutionAcceptTriggered);
        messageBroker.Unsubscribe<QuestAcceptanceFinished>(Handle_QuestAcceptanceFinished);
        messageBroker.Unsubscribe<QuestAcceptanceJournalFlushRequested>(Handle_QuestAcceptanceJournalFlushRequested);
        messageBroker.Unsubscribe<QuestAcceptanceStarted>(Handle_QuestAcceptanceStarted);
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Unsubscribe<RequestQuestAcceptanceJournal>(Handle_RequestQuestAcceptanceJournal);
        acceptingQuests.Clear();
        messageBroker.Unsubscribe<RequestQuestSolutionAccept>(Handle_RequestQuestSolutionAccept);
        messageBroker.Unsubscribe<NetworkQuestSolutionAccepted>(Handle_NetworkQuestSolutionAccepted);
        messageBroker.Unsubscribe<NetworkQuestSolutionAcceptRejected>(Handle_NetworkQuestSolutionAcceptRejected);
    }

    public bool TryTakeQuestHero(out Hero hero)
    {
        // An extra call during replay must fail rather than create an unregistered hero.
        hero = questHeroes?.Dequeue();
        return hero != null;
    }

    public void RunWhenAccepted(IssueBase issue, Action request)
    {
        if (pendingAccepts.TryGetValue(issue, out var waiting)) waiting.Add(request);
        else request();
    }

    private void Handle_QuestSolutionAcceptTriggered(MessagePayload<QuestSolutionAcceptTriggered> payload)
    {
        if (ModInformation.IsServer)
        {
            return;
        }

        var issue = payload.What.Issue;
        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId) ||
            !issueResolver.TryResolve(issueOwnerId, issue.StringId, out _, out _, out var descriptor))
        {
            if (issue.IssueQuest == null) conversationGuard.EndUnavailableAccept(issue.IssueOwner);
            return;
        }

        if (descriptor.QuestSolutionAcceptStrategy is IQuestHeroAcceptStrategy)
        {
            if (pendingHeroAccept.Giver != null) return;
            var difficulty = Campaign.Current.Models.IssueModel.GetIssueDifficultyMultiplier();
            pendingHeroAccept = (issueOwnerId, issue.StringId, issue.IssueOwner);

            // DoOption defers the giver's answer until OnConversationActivate.
            var conversation = Campaign.Current.ConversationManager;
            if (conversation.IsConversationInProgress && conversation.OneToOneConversationHero == issue.IssueOwner)
                conversation.OnConversationDeactivate();

            network.SendAll(new RequestQuestSolutionAccept(issueOwnerId, issue.StringId, difficulty, Array.Empty<byte>()));
            return;
        }

        var captured = descriptor.QuestSolutionAcceptStrategy.Capture(issue);

        pendingAccepts.GetOrCreateValue(issue);
        network.SendAll(new RequestQuestSolutionAccept(issueOwnerId, issue.StringId, issue._issueDifficultyMultiplier, captured));

        var quest = issue.IssueQuest;
        if (quest == null) return;

        if (!acceptingQuests.ContainsKey(quest)) acceptingQuests.Add(quest, 0);
    }

    private void Handle_QuestAcceptanceStarted(MessagePayload<QuestAcceptanceStarted> payload)
    {
        if (ModInformation.IsServer) return;
        var quest = payload.What.Quest;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId) ||
            !issueResolver.TryResolve(issueOwnerId, issue.StringId, out _, out _, out _)) return;

        // StartQuest runs before the acceptance callback writes its introduction, sometimes on a later dialogue turn.
        if (!acceptingQuests.ContainsKey(quest)) acceptingQuests.Add(quest, 0);
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload) => FlushAcceptanceJournals();

    private void Handle_QuestAcceptanceJournalFlushRequested(MessagePayload<QuestAcceptanceJournalFlushRequested> payload) => FlushAcceptanceJournals();

    private void Handle_QuestAcceptanceFinished(MessagePayload<QuestAcceptanceFinished> payload)
    {
        FlushAcceptanceJournals();
        if (payload.What.Quest != null) acceptingQuests.Remove(payload.What.Quest);
        else
        {
            acceptingQuests.Clear();
            if (pendingHeroAccept.Giver == null) return;

            // A forced exit while waiting must not continue this option in the next conversation.
            Campaign.Current.ConversationManager._executeDoOptionContinue = false;
            pendingHeroAccept = default;
        }
    }

    private void FlushAcceptanceJournals()
    {
        if (ModInformation.IsServer || acceptingQuests.Count == 0) return;

        foreach (var entry in acceptingQuests.ToArray())
        {
            var quest = entry.Key;
            var issue = IssueManager.GetIssueOfQuest(quest);
            if (issue == null || !quest.IsOngoing)
            {
                acceptingQuests.Remove(quest);
                continue;
            }

            // The callback can update a discrete log after AddLog has announced it.
            for (var index = entry.Value; index < quest.JournalEntries.Count; index++)
                SendAcceptanceLog(issue, quest, index);

            acceptingQuests[quest] = quest.JournalEntries.Count;
        }
    }

    private void SendAcceptanceLog(IssueBase issue, QuestBase quest, int index)
    {
        if (objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
            network.SendAll(new RequestQuestAcceptanceJournal(issueOwnerId, issue.StringId, index, quest.JournalEntries[index]));
    }

    private void Handle_RequestQuestAcceptanceJournal(MessagePayload<RequestQuestAcceptanceJournal> payload)
    {
        if (ModInformation.IsClient || !(payload.Who is NetPeer peer) ||
            !playerManager.TryGetPlayer(peer, out var player)) return;

        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!ownership.TryGetOwner(data.IssueOwnerId, data.IssueId, out var owner) || owner != player.ControllerId ||
                !issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                issue.IssueQuest == null || !issue.IssueQuest.IsOngoing || data.Text == null ||
                !objectManager.TryGetObjectWithLogging<Hero>(player.HeroId, out var playerHero)) return;

            var quest = issue.IssueQuest;
            // An accept strategy may already have written this stage; repeated packets must not duplicate it.
            if (data.Index < quest.JournalEntries.Count) return;
            if (data.Index != quest.JournalEntries.Count)
            {
                Logger.Warning("Ignoring out-of-order acceptance journal {index} for {issue}", data.Index, data.IssueId);
                return;
            }

            using (new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo))
            {
                quest._journalEntries.Add(new JournalLog(data.Time, data.Text, data.TaskName, data.Progress, data.Range, data.Type));
                CampaignEventDispatcher.Instance.OnQuestLogAdded(quest, true);
            }
        }, context: nameof(QuestSolutionAcceptCoordinator));
    }

    private void Handle_RequestQuestSolutionAccept(MessagePayload<RequestQuestSolutionAccept> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        if (!(payload.Who is NetPeer peer) || !playerManager.TryGetPlayer(peer, out var player))
        {
            Logger.Error("Received {message} without a registered player peer", nameof(RequestQuestSolutionAccept));
            return;
        }

        var data = payload.What;

        GameThread.RunSafe(() => AcceptOnServer(peer, player, data), context: nameof(QuestSolutionAcceptCoordinator));
    }

    private void AcceptOnServer(NetPeer peer, Player player, RequestQuestSolutionAccept data)
    {
        if (!objectManager.TryGetObjectWithLogging<Hero>(player.HeroId, out var playerHero))
        {
            Reject(peer, data);
            return;
        }

        if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out var descriptor) ||
            !issue.IsOngoingWithoutQuest ||
            (descriptor.QuestSolutionAcceptStrategy is IQuestHeroAcceptStrategy &&
                (playerHero.PartyBelongedTo == null || !playerManager.TryGetCurrentPlayer(peer, out _))) ||
            (issue.GetType().Name == "TheConquestOfSettlementIssue" &&
                !conversationTracker.TryGet(data.IssueOwnerId, player.ControllerId, data.IssueId)) ||
            !acceptPreconditions.CanTake(issue, playerHero, player.ControllerId) ||
            !ownership.TrySetOwner(data.IssueOwnerId, data.IssueId, player.ControllerId))
        {
            Reject(peer, data);
            return;
        }

        var dueTime = issue.IssueDueTime;
        var captured = data.Captured;
        var strategy = descriptor.QuestSolutionAcceptStrategy;
        var heroStrategy = strategy as IQuestHeroAcceptStrategy;
        var created = heroStrategy == null ? null : new List<Hero>();
        string[] heroIds = null;

        try
        {
            // Creates the quest object the owner's outcomes run on, unless its accept strategy starts it, it registers no events
            using (new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo))
            {
                using (new IssueDifficultyOverride(data.DifficultyMultiplier))
                {
                    if (heroStrategy == null) issue.StartIssueWithQuest();
                    else
                    {
                        heroIds = CreateQuestHeroes(issue, heroStrategy, created);
                        captured = strategy.Capture(issue);
                    }
                }
            }

            if (issue.IssueQuest.IsTrackEnabled) issue.IssueQuest.ToggleTrackedObjects();

            if (heroStrategy == null) strategy.Apply(issue, captured);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Starting the quest of {issue} failed", data.IssueId);
            ownership.Remove(data.IssueOwnerId);
            using var owner = heroStrategy == null ? null : new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo);
            OfferAgain(issue, dueTime, created);
            Reject(peer, data);
            return;
        }

        journalPeers.Remember(issue, player.ControllerId);
        var accepted = new NetworkQuestSolutionAccepted(data.IssueOwnerId, data.IssueId, player.ControllerId,
            data.DifficultyMultiplier, captured, issue.IssueQuest?.QuestDueTime.NumTicks ?? 0, issue.IssueQuest != null, heroIds);
        if (heroStrategy == null) network.SendAll(accepted);
        else
        {
            network.Send(peer, accepted);
            network.SendAllBut(peer, new NetworkQuestSolutionAccepted(data.IssueOwnerId, data.IssueId,
                player.ControllerId, data.DifficultyMultiplier, Array.Empty<byte>()));
        }
        messageBroker.Publish(this, new QuestSolutionAcceptedOnServer(
            data.IssueOwnerId, data.IssueId, player.ControllerId));
    }

    private string[] CreateQuestHeroes(IssueBase issue, IQuestHeroAcceptStrategy strategy, List<Hero> created)
    {
        // A throwing constructor can leave heroes behind before IssueQuest is assigned.
        void RememberHero(MessagePayload<InstanceCreated<Hero>> payload)
        {
            if (GameThread.Instance.IsGameThread && issue.IssueQuest == null) created.Add(payload.What.Instance);
        }

        messageBroker.Subscribe<InstanceCreated<Hero>>(RememberHero);
        try
        {
            issue.StartIssueWithQuest();
        }
        finally
        {
            messageBroker.Unsubscribe<InstanceCreated<Hero>>(RememberHero);
        }

        var heroes = strategy.GetCreatedHeroes(issue.IssueQuest);
        if (!created.SequenceEqual(heroes))
            throw new InvalidOperationException("Quest heroes do not match their creation order.");

        var ids = new string[heroes.Length];
        for (var i = 0; i < heroes.Length; i++)
            if (!objectManager.TryGetIdWithLogging(heroes[i], out ids[i]))
                throw new InvalidOperationException("Quest hero was not registered.");

        return ids;
    }

    // Undoes a half-finished accept on the server, so the refused client's reopened offer can still be taken
    private void OfferAgain(IssueBase issue, CampaignTime dueTime, List<Hero> created)
    {
        try
        {
            var strayQuest = issue.IssueQuest;

            // set to null first so cancelling the quest does not finalize the issue
            issue.IssueQuest = null;
            issue._issueState = IssueBase.IssueState.Ongoing;
            issue.IsTriedToSolveBefore = false;
            issue.IssueDueTime = dueTime;

            if (strayQuest != null && strayQuest.IsOngoing)
            {
                using var suppression = created == null ? new AllowedThread() : null;
                strayQuest.CompleteQuestWithCancel();
            }
        }
        catch (Exception e)
        {
            Logger.Error(e, "Offering {issue} again after a failed accept failed", issue.StringId);
        }
        finally
        {
            journal.DiscardArchive(issue);
        }

        if (created == null) return;
        foreach (var hero in created)
        {
            try
            {
                if (hero.IsAlive) KillCharacterAction.ApplyByRemove(hero);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Removing a hero of refused quest {issue} failed", issue.StringId);
            }
        }
    }

    private void Reject(NetPeer peer, RequestQuestSolutionAccept data)
    {
        long? dueTime = issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) &&
            issue.IsOngoingWithoutQuest ? issue.IssueDueTime.NumTicks : (long?)null;
        network.Send(peer, new NetworkQuestSolutionAcceptRejected(data.IssueOwnerId, data.IssueId, dueTime));
    }

    private void Handle_NetworkQuestSolutionAccepted(MessagePayload<NetworkQuestSolutionAccepted> payload)
    {
        if (ModInformation.IsServer)
        {
            return;
        }

        var data = payload.What;

        // An issue the server just made can still wait behind the giver's ended one
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out var descriptor))
            {
                FinishHeroAccept(data.IssueOwnerId, data.IssueId, accepted: false);
                if (data.CreatedHeroIds != null && data.ControllerId == controllerIdProvider.ControllerId)
                    network.SendAll(new RequestQuestOutcome(data.IssueOwnerId, data.IssueId, IssueOutcome.QuestCancel));
                if (issue?.StringId == data.IssueId)
                    pendingAccepts.Remove(issue);
                return;
            }

            ownership.TrySetOwner(data.IssueOwnerId, data.IssueId, data.ControllerId);

            if (data.ControllerId == controllerIdProvider.ControllerId)
            {
                if (descriptor.QuestSolutionAcceptStrategy is IQuestHeroAcceptStrategy strategy)
                {
                    StartWithServerHeroes(issue, strategy, data);
                    return;
                }

                if (issue.IssueQuest != null)
                    messageBroker.Publish(this, new QuestJournalChanged(issue.IssueQuest));
                // Journal and ending requests share the reliable ordered channel.
                if (pendingAccepts.TryGetValue(issue, out var waiting))
                {
                    pendingAccepts.Remove(issue);
                    foreach (var request in waiting) request();
                }
            }
            else
            {
                // No quest object here, its dialogs would answer this player's conversations too
                pendingAccepts.Remove(issue);
                issue._issueDifficultyMultiplier = data.DifficultyMultiplier;
                issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                issue.IssueDueTime = CampaignTime.Never;

                if (descriptor.QuestSolutionAcceptStrategy is not IQuestHeroAcceptStrategy)
                    descriptor.QuestSolutionAcceptStrategy.Apply(issue, data.Captured);
            }

            if (data.HasQuestDueTime && issue.IssueQuest != null)
                issue.IssueQuest.ChangeQuestDueTime(new CampaignTime(data.QuestDueTimeTicks));

            messageBroker.Publish(this, new QuestSolutionAcceptedOnClient(issue, data.ControllerId));
        }, data.IssueOwnerId), context: nameof(QuestSolutionAcceptCoordinator));
    }

    private void StartWithServerHeroes(IssueBase issue, IQuestHeroAcceptStrategy strategy, NetworkQuestSolutionAccepted data)
    {
        if (issue.IssueQuest != null) return;

        var accepted = false;
        try
        {
            if (pendingHeroAccept.GiverId != data.IssueOwnerId || pendingHeroAccept.IssueId != data.IssueId) return;

            var heroes = new Queue<Hero>();
            foreach (var id in data.CreatedHeroIds ?? Array.Empty<string>())
            {
                if (!objectManager.TryGetObjectWithLogging<Hero>(id, out var hero)) return;
                heroes.Enqueue(hero);
            }

            using var replay = new AllowedThread();
            using var difficulty = new IssueDifficultyOverride(data.DifficultyMultiplier);
            questHeroes = heroes;
            try
            {
                issue.StartIssueWithQuest();
                if (heroes.Count != 0)
                    throw new InvalidOperationException("The quest did not use all of the server's heroes.");
            }
            finally
            {
                questHeroes = null;
            }

            strategy.Apply(issue, data.Captured);
            if (data.HasQuestDueTime)
                issue.IssueQuest.ChangeQuestDueTime(new CampaignTime(data.QuestDueTimeTicks));
            accepted = true;
        }
        finally
        {
            // Leave replay before the offer consequence so the owner's start journal reaches the server.
            FinishHeroAccept(data.IssueOwnerId, data.IssueId, accepted);
            if (!accepted)
                network.SendAll(new RequestQuestOutcome(data.IssueOwnerId, data.IssueId, IssueOutcome.QuestCancel));
        }

        messageBroker.Publish(this, new QuestSolutionAcceptedOnClient(issue, data.ControllerId));
    }

    private bool FinishHeroAccept(string giverId, string issueId, bool accepted)
    {
        if (pendingHeroAccept.GiverId != giverId || pendingHeroAccept.IssueId != issueId) return false;

        var giver = pendingHeroAccept.Giver;
        pendingHeroAccept = default;
        var conversation = Campaign.Current.ConversationManager;
        if (conversation.IsConversationInProgress && conversation.OneToOneConversationHero == giver)
        {
            if (accepted) conversation.OnConversationActivate();
            else
            {
                conversationGuard.EndUnavailableAccept(giver);
                conversation._executeDoOptionContinue = false;
                conversation.EndConversation();
            }
        }
        return true;
    }

    private void Handle_NetworkQuestSolutionAcceptRejected(MessagePayload<NetworkQuestSolutionAcceptRejected> payload)
    {
        if (ModInformation.IsServer)
        {
            return;
        }

        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            // The paused dialogue needs the refusal now. No local quest was constructed.
            if (FinishHeroAccept(data.IssueOwnerId, data.IssueId, accepted: false)) return;

            // Cancelling the stray quest takes its dialog lines, which the player may still be answering
            conversationGuard.RunWhenNotTalkingTo(() => CancelStrayQuest(data), data.IssueOwnerId);
        }, context: nameof(QuestSolutionAcceptCoordinator));
    }

    private void CancelStrayQuest(NetworkQuestSolutionAcceptRejected data)
    {
        if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _))
        {
            if (issue?.StringId == data.IssueId)
                pendingAccepts.Remove(issue);
            return;
        }

        pendingAccepts.Remove(issue);

        var strayQuest = issue.IssueQuest;
        if (strayQuest == null)
        {
            return;
        }

        acceptingQuests.Remove(strayQuest);

        // set to null first so cancelling the quest does not finalize the issue the winner owns
        issue.IssueQuest = null;

        // This player never held the issue, so its ending must not be credited to them
        issue.IsTriedToSolveBefore = false;

        // With no winner the server still offers the issue, so undo the local accept
        // Read when this runs, which keeps message order, so a winner's accept that came first is in even if it waited
        var hasOwner = ownership.TryGetOwner(data.IssueOwnerId, data.IssueId, out _);
        if (!hasOwner)
        {
            issue._issueState = IssueBase.IssueState.Ongoing;
        }

        using (new AllowedThread())
        {
            strayQuest.CompleteQuestWithCancel();
        }

        journal.DiscardArchive(issue);
        if (data.IssueDueTimeTicks.HasValue && !hasOwner)
            issue.IssueDueTime = new CampaignTime(data.IssueDueTimeTicks.Value);
    }
}
