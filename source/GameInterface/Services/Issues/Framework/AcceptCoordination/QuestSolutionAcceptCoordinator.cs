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
using System.Threading;
using TaleWorlds.CampaignSystem;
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
    private readonly IQuestHeroCleanup cleanup;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly ConditionalWeakTable<IssueBase, List<Action>> pendingAccepts = new();
    // Replies identify the issue, so an abandoned request still owns its reply until it arrives.
    private readonly HashSet<(string GiverId, string IssueId)> abandonedHeroAccepts = new();
    private (string GiverId, string IssueId, Hero Giver, Timer Timer) pendingHeroAccept;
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
        IQuestHeroCleanup cleanup,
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
        this.cleanup = cleanup;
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
        pendingHeroAccept.Timer?.Dispose();
        pendingHeroAccept = default;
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
            if (abandonedHeroAccepts.Contains((issueOwnerId, issue.StringId)))
            {
                conversationGuard.EndUnavailableAccept(issue.IssueOwner);
                return;
            }

            var difficulty = Campaign.Current.Models.IssueModel.GetIssueDifficultyMultiplier();
            // Campaign time can be paused in dialogue. A queued timeout belongs to this offer only.
            Timer timer = null;
            timer = new Timer(_ => GameThread.EnqueueSafe(() =>
            {
                if (pendingHeroAccept.Timer == timer) AbandonHeroAccept();
            }, context: nameof(QuestSolutionAcceptCoordinator)), null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
            pendingHeroAccept = (issueOwnerId, issue.StringId, issue.IssueOwner, timer);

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
            AbandonHeroAccept();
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

        var strategy = descriptor.QuestSolutionAcceptStrategy;
        if (strategy is IQuestHeroAcceptStrategy heroes)
            StartQuestWithHeroes(peer, player, playerHero, data, issue, heroes);
        else
            StartQuest(peer, player, playerHero, data, issue, strategy);
    }

    private void StartQuest(NetPeer peer, Player player, Hero playerHero, RequestQuestSolutionAccept data,
        IssueBase issue, IQuestSolutionAcceptStrategy strategy)
    {
        var dueTime = issue.IssueDueTime;
        try
        {
            using (new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo))
            using (new IssueDifficultyOverride(data.DifficultyMultiplier))
            {
                issue.StartIssueWithQuest();
            }

            if (issue.IssueQuest.IsTrackEnabled) issue.IssueQuest.ToggleTrackedObjects();
            strategy.Apply(issue, data.Captured);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Starting the quest of {issue} failed", data.IssueId);
            ownership.Remove(data.IssueOwnerId);
            OfferAgain(issue, dueTime, quest =>
            {
                using (new AllowedThread()) quest.CompleteQuestWithCancel();
            });
            Reject(peer, data);
            return;
        }

        journalPeers.Remember(issue, player.ControllerId);
        network.SendAll(new NetworkQuestSolutionAccepted(data.IssueOwnerId, data.IssueId, player.ControllerId,
            data.DifficultyMultiplier, data.Captured, issue.IssueQuest?.QuestDueTime.NumTicks ?? 0, issue.IssueQuest != null));
        messageBroker.Publish(this, new QuestSolutionAcceptedOnServer(
            data.IssueOwnerId, data.IssueId, player.ControllerId));
    }

    private void StartQuestWithHeroes(NetPeer peer, Player player, Hero playerHero, RequestQuestSolutionAccept data,
        IssueBase issue, IQuestHeroAcceptStrategy strategy)
    {
        var dueTime = issue.IssueDueTime;
        var created = new List<Hero>();
        string[] heroIds;
        byte[] captured;
        try
        {
            using (new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo))
            using (new IssueDifficultyOverride(data.DifficultyMultiplier))
            {
                heroIds = CreateQuestHeroes(issue, strategy, created);
                captured = strategy.Capture(issue);
            }

            if (issue.IssueQuest.IsTrackEnabled) issue.IssueQuest.ToggleTrackedObjects();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Starting the quest of {issue} failed", data.IssueId);
            ownership.Remove(data.IssueOwnerId);
            using var owner = new MainHeroSubstitutionScope(playerHero, playerHero.PartyBelongedTo);
            // The new heroes already replicated, so cancellation must replicate their removal too.
            OfferAgain(issue, dueTime, quest => quest.CompleteQuestWithCancel());
            cleanup.Remove(created);
            Reject(peer, data);
            return;
        }

        journalPeers.Remember(issue, player.ControllerId);
        network.Send(peer, new NetworkQuestSolutionAccepted(data.IssueOwnerId, data.IssueId, player.ControllerId,
            data.DifficultyMultiplier, captured, issue.IssueQuest?.QuestDueTime.NumTicks ?? 0, issue.IssueQuest != null, heroIds));
        network.SendAllBut(peer, new NetworkQuestSolutionAccepted(data.IssueOwnerId, data.IssueId,
            player.ControllerId, data.DifficultyMultiplier, Array.Empty<byte>()));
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
    private void OfferAgain(IssueBase issue, CampaignTime dueTime, Action<QuestBase> cancel)
    {
        try
        {
            var strayQuest = issue.IssueQuest;

            // set to null first so cancelling the quest does not finalize the issue
            issue.IssueQuest = null;
            issue._issueState = IssueBase.IssueState.Ongoing;
            issue.IsTriedToSolveBefore = false;
            issue.IssueDueTime = dueTime;

            if (strayQuest?.IsOngoing == true) cancel(strayQuest);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Offering {issue} again after a failed accept failed", issue.StringId);
        }
        finally
        {
            journal.DiscardArchive(issue);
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
            var isOwner = data.ControllerId == controllerIdProvider.ControllerId;
            if (isOwner && abandonedHeroAccepts.Remove((data.IssueOwnerId, data.IssueId))) return;

            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out var descriptor))
            {
                if (isOwner && data.CreatedHeroIds != null)
                    CancelHeroAccept(data.IssueOwnerId, data.IssueId, TakeHeroAccept(data.IssueOwnerId, data.IssueId));
                if (issue?.StringId == data.IssueId)
                    pendingAccepts.Remove(issue);
                return;
            }

            ownership.TrySetOwner(data.IssueOwnerId, data.IssueId, data.ControllerId);

            if (isOwner)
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

        var giver = TakeHeroAccept(data.IssueOwnerId, data.IssueId);
        var accepted = false;
        try
        {
            if (giver == null) return;

            var heroes = new Queue<Hero>();
            foreach (var id in data.CreatedHeroIds ?? Array.Empty<string>())
            {
                if (!objectManager.TryGetObjectWithLogging<Hero>(id, out var hero)) return;
                heroes.Enqueue(hero);
            }

            using (new AllowedThread())
            using (new IssueDifficultyOverride(data.DifficultyMultiplier))
            {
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
            }

            // Run the offer consequence with patches live so the owner's start journal reaches the server.
            var conversation = Campaign.Current.ConversationManager;
            if (conversation.IsConversationInProgress && conversation.OneToOneConversationHero == giver)
                conversation.OnConversationActivate();
            accepted = true;
        }
        finally
        {
            if (!accepted) CancelHeroAccept(data.IssueOwnerId, data.IssueId, giver);
        }

        messageBroker.Publish(this, new QuestSolutionAcceptedOnClient(issue, data.ControllerId));
    }

    private Hero TakeHeroAccept(string giverId, string issueId)
    {
        if (pendingHeroAccept.GiverId != giverId || pendingHeroAccept.IssueId != issueId) return null;

        var giver = pendingHeroAccept.Giver;
        pendingHeroAccept.Timer.Dispose();
        pendingHeroAccept = default;
        return giver;
    }

    private void AbandonHeroAccept()
    {
        if (pendingHeroAccept.Giver == null) return;
        var (giverId, issueId, _, _) = pendingHeroAccept;
        abandonedHeroAccepts.Add((giverId, issueId));
        // Cancel follows the request on the ordered channel even if its answer never comes.
        CancelHeroAccept(giverId, issueId, TakeHeroAccept(giverId, issueId));
    }

    private void CancelHeroAccept(string giverId, string issueId, Hero giver)
    {
        try
        {
            network.SendAll(new RequestQuestOutcome(giverId, issueId, IssueOutcome.QuestCancel));
        }
        finally
        {
            if (giver != null) CloseHeroOffer(giver);
        }
    }

    private void CloseHeroOffer(Hero giver)
    {
        var conversation = Campaign.Current.ConversationManager;
        // A forced exit must not continue the option in the next conversation.
        conversation._executeDoOptionContinue = false;
        if (!conversation.IsConversationInProgress || conversation.OneToOneConversationHero != giver) return;

        conversationGuard.EndUnavailableAccept(giver);
        conversation.EndConversation();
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
            // Neither a paused nor an abandoned offer constructed a local quest to cancel.
            if (abandonedHeroAccepts.Remove((data.IssueOwnerId, data.IssueId))) return;
            var giver = TakeHeroAccept(data.IssueOwnerId, data.IssueId);
            if (giver != null)
            {
                CloseHeroOffer(giver);
                return;
            }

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
