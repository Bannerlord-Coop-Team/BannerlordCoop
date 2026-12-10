using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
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
/// Judges each of the owner's briefed tournaments once on the server and tells the owner what the thug says.
/// </summary>
internal interface IBettingFraudTournamentJudge
{
    // Server: these tournaments are never judged for the issue, because the owner was in them before the briefing
    void MarkSettled(string issueId, IEnumerable<string> sessionIds);

    // Server: sends the quest's counts to the owner, with what the thug says when a tournament was judged
    void SendProgress(Quest quest, ConversationState state);
}

internal class BettingFraudTournamentJudge : IBettingFraudTournamentJudge, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudTournamentJudge>();

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueOwnerResolver owners;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IPlayerManager players;
    // Tournaments each issue was already judged for, or that ran before the owner was briefed
    private readonly Dictionary<string, HashSet<string>> settledSessions = new();

    public BettingFraudTournamentJudge(IMessageBroker broker, INetwork network, IObjectManager objectManager,
        IIssueOwnerResolver owners, IOutcomeDispatcher dispatcher, IPlayerManager players)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.owners = owners;
        this.dispatcher = dispatcher;
        this.players = players;
        broker.Subscribe<TournamentSessionUpdated>(HandleUpdated);
        broker.Subscribe<TournamentSessionRemoved>(HandleRemoved);
        broker.Subscribe<IssueOutcomeObserved>(HandleIssueEnded);
    }

    public void Dispose()
    {
        broker.Unsubscribe<TournamentSessionUpdated>(HandleUpdated);
        broker.Unsubscribe<TournamentSessionRemoved>(HandleRemoved);
        broker.Unsubscribe<IssueOutcomeObserved>(HandleIssueEnded);
    }

    // Matches the slot the tournament session keeps for the player, an npc replacing a departed player is not them
    internal static bool IsOwnerContestant(TournamentContestantData contestant, string controllerId)
    {
        return contestant.IsHuman && !contestant.IsReplaced && contestant.ControllerId == controllerId;
    }

    // What the thug tells the owner after this tournament, None while the owner's result is still open.
    // Directive values are round indexes, so losing at that round fixes the tournament.
    internal static ConversationState Classify(TournamentSessionSnapshot snapshot, string controllerId, Directives directive)
    {
        var slotId = snapshot.Contestants.FirstOrDefault(contestant => IsOwnerContestant(contestant, controllerId))?.SlotId;
        if (slotId == null || directive == Directives.None)
        {
            return ConversationState.None;
        }

        var lostRound = FindRoundLost(snapshot, slotId);
        if (lostRound != null)
        {
            if (lostRound.RoundIndex == (int)directive)
            {
                return ConversationState.SmallReward;
            }

            if (lostRound.RoundIndex < (int)directive)
            {
                return ConversationState.MinorOffense;
            }

            return ConversationState.MajorOffense;
        }

        if (snapshot.IsCompleted && snapshot.WinnerSlotId == slotId)
        {
            if (directive == Directives.WinTheTournament)
            {
                return ConversationState.SmallReward;
            }

            return ConversationState.MajorOffense;
        }

        return ConversationState.None;
    }

    public void MarkSettled(string issueId, IEnumerable<string> sessionIds)
    {
        GetSettledSessions(issueId).UnionWith(sessionIds);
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

    private static TournamentRoundData FindRoundLost(TournamentSessionSnapshot snapshot, string slotId)
    {
        return snapshot.Rounds.FirstOrDefault(round => round.Matches.Any(match =>
            match.State == (int)TournamentMatch.MatchState.Finished &&
            match.Teams.Any(team => team.ParticipantSlotIds.Contains(slotId)) &&
            !match.WinnerSlotIds.Contains(slotId)));
    }

    private void HandleUpdated(MessagePayload<TournamentSessionUpdated> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var snapshot = payload.What.Snapshot;
        GameThread.RunSafe(() => dispatcher.RunAsOwners<Quest>(quest => Judge(quest, snapshot)),
            context: nameof(BettingFraudTournamentJudge));
    }

    private void HandleRemoved(MessagePayload<TournamentSessionRemoved> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var sessionId = payload.What.SessionId;
        GameThread.RunSafe(() =>
        {
            foreach (var settled in settledSessions.Values)
            {
                settled.Remove(sessionId);
            }
        }, context: nameof(BettingFraudTournamentJudge));
    }

    private void HandleIssueEnded(MessagePayload<IssueOutcomeObserved> payload)
    {
        var issueId = payload.What.Issue.StringId;
        GameThread.RunSafe(() => settledSessions.Remove(issueId), context: nameof(BettingFraudTournamentJudge));
    }

    // Runs as the owner, inside RunAsOwners
    private void Judge(Quest quest, TournamentSessionSnapshot snapshot)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (quest._currentDirective == Directives.None || !owners.TryGetOwnerControllerId(issue, out var controllerId))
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
        var state = Apply(quest, result);
        Logger.Information("Betting fraud {issue} judged {state} for {controller}: fixed {fixedCount}, minor {minorCount}",
            issue.StringId, state, controllerId, quest._fixedTournamentCount, quest._minorOffensiveCount);
        SendProgress(quest, state);
    }

    // Returns what the thug tells the owner, which vanilla picks from the quest's counts
    private static ConversationState Apply(Quest quest, ConversationState result)
    {
        switch (result)
        {
            case ConversationState.SmallReward:
                // The progress log is the owner's, so bind vanilla's field to its mirrored row
                quest._startLog ??= quest.JournalEntries.FirstOrDefault(log => log.Range == Quest.TournamentFixCount) ??
                    new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), null, quest._fixedTournamentCount, Quest.TournamentFixCount);
                quest.IncreaseFixedTournamentCount();
                // Vanilla pays this in the thug's dialog condition, which runs on the owner's client.
                // The last fix's BigReward is paid by the success branch instead.
                if (quest._afterTournamentConversationState == ConversationState.SmallReward)
                {
                    GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, Quest.SmallReward);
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

        return quest._afterTournamentConversationState;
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
}
