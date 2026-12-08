using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Localization;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Judges the owner's briefed tournaments on the server and keeps the owner's counts in step with the server's.
/// </summary>
internal interface IBettingFraudTournamentHandler
{
    // Owner's client: tells the server the directive the thug gave before the owner joins the tournament
    void SendBriefing(Quest quest);

    // Server: sends the quest's counts to the owner, with what the thug says when a tournament was judged
    void SendProgress(Quest quest, ConversationState state);
}

internal class BettingFraudTournamentHandler : IBettingFraudTournamentHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudTournamentHandler>();

    internal const int TournamentFixCount = 5;
    internal const int SmallReward = 250;

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver owners;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly IPlayerManager players;
    private readonly ITournamentSessionRegistry sessions;
    // Tournaments each issue was already judged for, or that ran before the owner was briefed
    private readonly Dictionary<string, HashSet<string>> settledSessions = new();

    public BettingFraudTournamentHandler(IMessageBroker broker, INetwork network, IObjectManager objectManager,
        IIssueResolver issueResolver, IIssueOwnerResolver owners, IOutcomeDispatcher dispatcher,
        IIssueConversationGuard conversationGuard, IPlayerManager players, ITournamentSessionRegistry sessions)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.owners = owners;
        this.dispatcher = dispatcher;
        this.conversationGuard = conversationGuard;
        this.players = players;
        this.sessions = sessions;
        broker.Subscribe<RequestBettingFraudBriefing>(HandleBriefing);
        broker.Subscribe<TournamentSessionUpdated>(HandleUpdated);
        broker.Subscribe<NetworkBettingFraudProgress>(HandleProgress);
    }

    public void Dispose()
    {
        broker.Unsubscribe<RequestBettingFraudBriefing>(HandleBriefing);
        broker.Unsubscribe<TournamentSessionUpdated>(HandleUpdated);
        broker.Unsubscribe<NetworkBettingFraudProgress>(HandleProgress);
    }

    public void SendBriefing(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null)
        {
            Logger.Warning("Found no issue for {quest}, the betting fraud directive was not sent", quest.StringId);
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
        {
            return;
        }

        string notableId = null;
        if (quest._counterOfferNotable != null && !objectManager.TryGetIdWithLogging(quest._counterOfferNotable, out notableId))
        {
            return;
        }

        network.SendAll(new RequestBettingFraudBriefing(issueOwnerId, issue.StringId, (int)quest._currentDirective,
            notableId, quest._counterOfferAccepted));
    }

    public void SendProgress(Quest quest, ConversationState state)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null ||
            !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId) ||
            !owners.TryGetOwnerControllerId(issue, out var controllerId) ||
            !players.TryGetPeer(controllerId, out var peer))
        {
            Logger.Warning("Could not send the betting fraud progress of {quest} to its owner", quest.StringId);
            return;
        }

        network.Send(peer, new NetworkBettingFraudProgress(issueOwnerId, issue.StringId,
            quest._fixedTournamentCount, quest._minorOffensiveCount, (int)state));
    }

    // What the thug tells the owner after this tournament, None while the owner's result is still open.
    // Directive values are round indexes, so losing at that round fixes the tournament.
    internal static ConversationState Classify(TournamentSessionSnapshot snapshot, string controllerId, Directives directive)
    {
        var slotId = snapshot.Contestants.FirstOrDefault(contestant => contestant.IsHuman &&
            !contestant.IsReplaced && contestant.ControllerId == controllerId)?.SlotId;
        if (slotId == null || directive == Directives.None)
        {
            return ConversationState.None;
        }

        var lostRound = snapshot.Rounds.FirstOrDefault(round => round.Matches.Any(match =>
            match.State == (int)TournamentMatch.MatchState.Finished &&
            match.Teams.Any(team => team.ParticipantSlotIds.Contains(slotId)) &&
            !match.WinnerSlotIds.Contains(slotId)));
        if (lostRound != null)
        {
            if (lostRound.RoundIndex == (int)directive)
            {
                return ConversationState.SmallReward;
            }

            return lostRound.RoundIndex < (int)directive ? ConversationState.MinorOffense : ConversationState.MajorOffense;
        }

        if (snapshot.IsCompleted && snapshot.WinnerSlotId == slotId)
        {
            return directive == Directives.WinTheTournament ? ConversationState.SmallReward : ConversationState.MajorOffense;
        }

        return ConversationState.None;
    }

    private void HandleBriefing(MessagePayload<RequestBettingFraudBriefing> payload)
    {
        if (!(payload.Who is NetPeer peer))
        {
            return;
        }

        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _))
            {
                return;
            }

            if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
            {
                Logger.Information("Refused the betting fraud directive of {issue} because the quest is no longer active", data.IssueId);
                return;
            }

            if (!owners.TryResolveRequestingOwner(issue, peer, out var controllerId, out _, out _))
            {
                return;
            }

            var directive = (Directives)data.Directive;
            if (directive != Directives.LoseAt3RdRound && directive != Directives.LoseAt4ThRound &&
                directive != Directives.WinTheTournament)
            {
                Logger.Warning("Refused the betting fraud directive {directive} of {issue}", data.Directive, data.IssueId);
                return;
            }

            quest._currentDirective = directive;
            quest._counterOfferAccepted = false;
            if (quest._fixedTournamentCount == TournamentFixCount - 1 && data.CounterOfferNotableId != null &&
                objectManager.TryGetObjectWithLogging<Hero>(data.CounterOfferNotableId, out var notable))
            {
                quest._counterOfferNotable = notable;
                quest._counterOfferAccepted = data.CounterOfferAccepted;
            }

            // A tournament the owner was already in started before this briefing
            var settled = GetSettledSessions(issue.StringId);
            foreach (var snapshot in sessions.GetAll().Where(snapshot =>
                snapshot.Contestants.Any(contestant => contestant.IsHuman && contestant.ControllerId == controllerId)))
            {
                settled.Add(snapshot.SessionId);
            }

            Logger.Information("Betting fraud {issue} briefed {controller} with {directive}, counter offer accepted {accepted}",
                data.IssueId, controllerId, directive, quest._counterOfferAccepted);
        }, context: nameof(BettingFraudTournamentHandler));
    }

    private void HandleUpdated(MessagePayload<TournamentSessionUpdated> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var snapshot = payload.What.Snapshot;
        if (snapshot == null)
        {
            return;
        }

        GameThread.RunSafe(() => dispatcher.RunAsOwners<Quest>(quest => Judge(quest, snapshot)),
            context: nameof(BettingFraudTournamentHandler));
    }

    // Runs as the owner, inside RunAsOwners
    private void Judge(Quest quest, TournamentSessionSnapshot snapshot)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (quest._currentDirective == Directives.None || issue == null ||
            !owners.TryGetOwnerControllerId(issue, out var controllerId))
        {
            return;
        }

        var settled = GetSettledSessions(issue.StringId);
        if (settled.Contains(snapshot.SessionId))
        {
            return;
        }

        var result = Classify(snapshot, controllerId, quest._currentDirective);
        if (result == ConversationState.None)
        {
            return;
        }

        settled.Add(snapshot.SessionId);
        Apply(quest, result);
        Logger.Information("Betting fraud {issue} judged {result} for {controller}: fixed {fixedCount}, minor {minorCount}",
            issue.StringId, quest._afterTournamentConversationState, controllerId,
            quest._fixedTournamentCount, quest._minorOffensiveCount);
        SendProgress(quest, quest._afterTournamentConversationState);
    }

    private static void Apply(Quest quest, ConversationState result)
    {
        switch (result)
        {
            case ConversationState.SmallReward:
                // The progress log is the owner's, so bind vanilla's field to its mirrored row
                quest._startLog ??= quest.JournalEntries.FirstOrDefault(log => log.Range == TournamentFixCount) ??
                    new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), null, quest._fixedTournamentCount, TournamentFixCount);
                quest.IncreaseFixedTournamentCount();
                if (quest._afterTournamentConversationState == ConversationState.SmallReward)
                {
                    // Vanilla pays this in the thug's dialog condition, which runs on the owner's client
                    GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, SmallReward);
                }
                break;
            case ConversationState.MinorOffense:
                quest.IncreaseMinorOffensive();
                break;
            case ConversationState.MajorOffense:
                quest._currentDirective = Directives.None;
                quest._afterTournamentConversationState = ConversationState.MajorOffense;
                break;
        }
    }

    private HashSet<string> GetSettledSessions(string issueId)
    {
        if (!settledSessions.TryGetValue(issueId, out var settled))
        {
            settled = new HashSet<string>();
            settledSessions[issueId] = settled;
        }

        return settled;
    }

    private void HandleProgress(MessagePayload<NetworkBettingFraudProgress> payload)
    {
        if (ModInformation.IsServer)
        {
            return;
        }

        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest))
            {
                Logger.Warning("Found no betting fraud quest for {issue}, skipping its progress", data.IssueId);
                return;
            }

            using var replay = new AllowedThread();
            using var journalReplay = new QuestJournalReplay();
            quest._fixedTournamentCount = data.FixedTournamentCount;
            quest._minorOffensiveCount = data.MinorOffensiveCount;
            quest._startLog?.UpdateCurrentProgress(data.FixedTournamentCount);

            var state = (ConversationState)data.ConversationState;
            if (state == ConversationState.None)
            {
                return;
            }

            // Vanilla's quest opens the thug's after tournament dialog on the next game menu
            quest._currentDirective = Directives.None;
            quest._afterTournamentConversationState = state;
            quest._startTournamentEndConversation = true;
        }, data.IssueOwnerId), context: nameof(BettingFraudTournamentHandler));
    }
}
