using Common;
using Common.Logging;
using Coop.Api.Messaging;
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

    // How the owner's tournament went against the directive: fixed (SmallReward), MinorOffense or MajorOffense.
    // None while the owner's result is still open.
    // Directive values are round indexes, so losing at that round fixes the tournament.
    internal static ConversationState Classify(TournamentSessionSnapshot snapshot, string controllerId, Directives directive)
    {
        var slotId = snapshot.FindPlayerContestant(controllerId)?.SlotId;
        if (slotId == null || directive == Directives.None)
        {
            return ConversationState.None;
        }

        var directiveRound = (int)directive;
        var lostRound = snapshot.FindRoundLost(slotId);
        if (lostRound != null)
        {
            if (lostRound.RoundIndex == directiveRound)
            {
                return ConversationState.SmallReward;
            }

            if (lostRound.RoundIndex < directiveRound)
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

    // False when the issue was already judged for this tournament
    internal bool TrySettle(string issueId, string sessionId)
    {
        return GetSettledSessions(issueId).Add(sessionId);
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

    // None while the owner's result is open or when the issue was already judged for this tournament
    internal ConversationState JudgeSession(string issueId, TournamentSessionSnapshot snapshot, string controllerId,
        Directives directive)
    {
        var outcome = Classify(snapshot, controllerId, directive);
        // Checked before settling, otherwise a tournament still in progress could never be judged once it ends
        if (outcome == ConversationState.None)
        {
            return ConversationState.None;
        }

        if (!TrySettle(issueId, snapshot.SessionId))
        {
            return ConversationState.None;
        }

        return outcome;
    }

    public void SendProgress(Quest quest, ConversationState state)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !owners.TryGetOwnerControllerId(issue, out var controllerId))
        {
            Logger.Warning("Could not send the betting fraud progress of {quest}, its issue or owner is missing", quest.StringId);
            return;
        }

        SendProgress(quest, issue, controllerId, state);
    }

    private void SendProgress(Quest quest, IssueBase issue, string controllerId, ConversationState state)
    {
        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
        {
            return;
        }

        if (!players.TryGetPeer(controllerId, out var peer))
        {
            Logger.Warning("Owner {controller} of betting fraud {quest} is not connected, progress not sent", controllerId, quest.StringId);
            return;
        }

        network.Send(peer, new NetworkBettingFraudProgress(issueOwnerId, issue.StringId,
            quest._fixedTournamentCount, quest._minorOffensiveCount, (int)state));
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

    // Runs as the owner, inside RunAsOwners
    private void Judge(Quest quest, TournamentSessionSnapshot snapshot)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (!owners.TryGetOwnerControllerId(issue, out var controllerId))
        {
            Logger.Warning("Betting fraud {quest} has no owner controller, tournament not judged", quest.StringId);
            return;
        }

        var outcome = JudgeSession(issue.StringId, snapshot, controllerId, quest._currentDirective);
        if (outcome == ConversationState.None)
        {
            return;
        }

        var state = Apply(quest, outcome);
        Logger.Information("Betting fraud {issue} judged {state} for {controller}: fixed {fixedCount}, minor {minorCount}",
            issue.StringId, state, controllerId, quest._fixedTournamentCount, quest._minorOffensiveCount);
        SendProgress(quest, issue, controllerId, state);
    }

    // Returns what the thug tells the owner, which vanilla picks from the quest's counts
    private static ConversationState Apply(Quest quest, ConversationState outcome)
    {
        quest._currentDirective = Directives.None;
        switch (outcome)
        {
            case ConversationState.SmallReward:
                BindProgressLog(quest);
                quest.IncreaseFixedTournamentCount();
                // IncreaseFixedTournamentCount sets SmallReward, or BigReward on the last fix. Vanilla pays SmallReward in the
                // thug's dialog condition on the owner's client, so the server pays it here, and the success branch pays BigReward.
                if (quest._afterTournamentConversationState == ConversationState.SmallReward)
                {
                    GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, Quest.SmallReward);
                }
                break;
            case ConversationState.MinorOffense:
                quest.IncreaseMinorOffensive();
                break;
            case ConversationState.MajorOffense:
                quest._afterTournamentConversationState = ConversationState.MajorOffense;
                break;
        }

        return quest._afterTournamentConversationState;
    }

    private void HandleRemoved(MessagePayload<TournamentSessionRemoved> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var sessionId = payload.What.SessionId;
        GameThread.RunSafe(() => ForgetSession(sessionId), context: nameof(BettingFraudTournamentJudge));
    }

    private void HandleIssueEnded(MessagePayload<IssueOutcomeObserved> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var issueId = payload.What.Issue.StringId;
        GameThread.RunSafe(() => ForgetIssue(issueId), context: nameof(BettingFraudTournamentJudge));
    }

    internal void ForgetSession(string sessionId)
    {
        foreach (var settled in settledSessions.Values)
        {
            settled.Remove(sessionId);
        }
    }

    internal void ForgetIssue(string issueId)
    {
        settledSessions.Remove(issueId);
    }

    // The progress log is the owner's, so bind vanilla's field to its mirrored row
    private static void BindProgressLog(Quest quest)
    {
        if (quest._startLog != null)
        {
            return;
        }

        quest._startLog = quest.JournalEntries.FirstOrDefault(log => log.Range == Quest.TournamentFixCount);
        if (quest._startLog != null)
        {
            return;
        }

        Logger.Warning("Found no mirrored progress log for betting fraud {quest}, counting on a detached one", quest.StringId);
        quest._startLog = new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), null, quest._fixedTournamentCount, Quest.TournamentFixCount);
    }
}
