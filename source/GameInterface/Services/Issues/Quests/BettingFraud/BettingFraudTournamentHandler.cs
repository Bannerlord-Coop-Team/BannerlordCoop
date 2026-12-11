using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using LiteNetLib;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Carries the thug's briefing from the owner to the server, and the server's judged counts back to the owner.
/// </summary>
internal interface IBettingFraudTournamentHandler
{
    // Owner's client: tells the server the directive the thug gave before the owner joins the tournament
    void SendBriefing(Quest quest);
}

internal class BettingFraudTournamentHandler : IBettingFraudTournamentHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudTournamentHandler>();

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly IBettingFraudTournamentJudge judge;
    private readonly ITournamentSessionRegistry sessions;
    private readonly IControllerIdProvider controllerIdProvider;

    public BettingFraudTournamentHandler(IMessageBroker broker, INetwork network, IObjectManager objectManager,
        IIssueResolver issueResolver, IIssueOwnerResolver owners, IIssueConversationGuard conversationGuard,
        IBettingFraudTournamentJudge judge, ITournamentSessionRegistry sessions, IControllerIdProvider controllerIdProvider)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.owners = owners;
        this.conversationGuard = conversationGuard;
        this.judge = judge;
        this.sessions = sessions;
        this.controllerIdProvider = controllerIdProvider;
        broker.Subscribe<RequestBettingFraudBriefing>(HandleBriefing);
        broker.Subscribe<NetworkBettingFraudProgress>(HandleProgress);
    }

    public void Dispose()
    {
        broker.Unsubscribe<RequestBettingFraudBriefing>(HandleBriefing);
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

        // A notable without an id only loses the counter offer, the directive still goes out
        string notableId = null;
        if (quest._counterOfferNotable != null)
        {
            objectManager.TryGetIdWithLogging(quest._counterOfferNotable, out notableId);
        }

        var controllerId = controllerIdProvider.ControllerId;
        var joinedSessionIds = sessions.GetAll()
            .Where(snapshot => snapshot.FindPlayerContestant(controllerId) != null)
            .Select(snapshot => snapshot.SessionId)
            .ToArray();

        network.SendAll(new RequestBettingFraudBriefing(issueOwnerId, issue.StringId, (int)quest._currentDirective,
            notableId, quest._counterOfferAccepted, joinedSessionIds));
    }

    // Vanilla only picks the counter offer notable for the last fix, so one sent earlier is stale
    internal static bool AcceptsCounterOffer(int fixedTournamentCount, string counterOfferNotableId)
    {
        return fixedTournamentCount == Quest.TournamentFixCount - 1 && counterOfferNotableId != null;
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
            if (directive == Directives.None)
            {
                Logger.Warning("Refused the empty betting fraud directive of {issue}", data.IssueId);
                return;
            }

            ApplyBriefing(quest, issue.StringId, directive, data);

            Logger.Information("Betting fraud {issue} briefed {controller} with {directive}, counter offer accepted {accepted}",
                data.IssueId, controllerId, directive, quest._counterOfferAccepted);
        }, context: nameof(BettingFraudTournamentHandler));
    }

    private void ApplyBriefing(Quest quest, string issueId, Directives directive, RequestBettingFraudBriefing data)
    {
        quest._currentDirective = directive;
        quest._counterOfferAccepted = false;
        if (AcceptsCounterOffer(quest._fixedTournamentCount, data.CounterOfferNotableId) &&
            objectManager.TryGetObjectWithLogging<Hero>(data.CounterOfferNotableId, out var notable))
        {
            quest._counterOfferNotable = notable;
            quest._counterOfferAccepted = data.CounterOfferAccepted;
        }

        judge.MarkSettled(issueId, data.JoinedSessionIds ?? Array.Empty<string>());
    }

    private void HandleProgress(MessagePayload<NetworkBettingFraudProgress> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _))
            {
                return;
            }

            if (!(issue.IssueQuest is Quest quest))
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
