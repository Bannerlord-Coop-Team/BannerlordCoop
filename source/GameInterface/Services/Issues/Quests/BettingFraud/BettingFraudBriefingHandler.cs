using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using LiteNetLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Carries the thug's briefing from the owner to the server.
/// </summary>
internal interface IBettingFraudBriefingHandler
{
    // Owner's client: tells the server the directive the thug gave before the owner joins the tournament
    void SendBriefing(Quest quest);
}

internal class BettingFraudBriefingHandler : IBettingFraudBriefingHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudBriefingHandler>();

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver owners;
    private readonly IBettingFraudTournamentJudge judge;
    private readonly ITournamentSessionRegistry sessions;

    public BettingFraudBriefingHandler(IMessageBroker broker, INetwork network, IObjectManager objectManager,
        IIssueResolver issueResolver, IIssueOwnerResolver owners, IBettingFraudTournamentJudge judge,
        ITournamentSessionRegistry sessions)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.owners = owners;
        this.judge = judge;
        this.sessions = sessions;
        broker.Subscribe<RequestBettingFraudBriefing>(HandleBriefing);
    }

    public void Dispose()
    {
        broker.Unsubscribe<RequestBettingFraudBriefing>(HandleBriefing);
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
        if (quest._counterOfferNotable != null && !objectManager.TryGetIdWithLogging(quest._counterOfferNotable, out notableId))
        {
            quest._counterOfferAccepted = false;
        }

        network.SendAll(new RequestBettingFraudBriefing(issueOwnerId, issue.StringId, (int)quest._currentDirective,
            notableId, quest._counterOfferAccepted));
    }

    // Vanilla only picks the counter offer notable for the last fix, so one sent earlier is stale
    private static bool AcceptsCounterOffer(int fixedTournamentCount, string counterOfferNotableId)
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

            ApplyBriefing(quest, issue.StringId, controllerId, directive, data);

            Logger.Information("Betting fraud {issue} briefed {controller} with {directive}, counter offer accepted {accepted}",
                data.IssueId, controllerId, directive, quest._counterOfferAccepted);
        }, context: nameof(BettingFraudBriefingHandler));
    }

    private void ApplyBriefing(Quest quest, string issueId, string controllerId, Directives directive,
        RequestBettingFraudBriefing data)
    {
        quest._currentDirective = directive;
        quest._counterOfferAccepted = false;
        if (AcceptsCounterOffer(quest._fixedTournamentCount, data.CounterOfferNotableId) &&
            objectManager.TryGetObjectWithLogging<Hero>(data.CounterOfferNotableId, out var notable))
        {
            quest._counterOfferNotable = notable;
            quest._counterOfferAccepted = data.CounterOfferAccepted;
        }

        // The owner sends the briefing before the join, so the tournament it is for isn't in the registry yet
        judge.MarkSettled(issueId, sessions.GetJoinedSessionIds(controllerId));
    }
}
