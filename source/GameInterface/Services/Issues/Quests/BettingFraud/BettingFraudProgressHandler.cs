using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Carries the server's judged counts to the owner, with what the thug tells them.
/// </summary>
internal interface IBettingFraudProgressHandler
{
    // Server: sends the quest's counts to the owner, with what the thug says when a tournament was judged
    void SendProgress(Quest quest, ConversationState state);
}

internal class BettingFraudProgressHandler : IBettingFraudProgressHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudProgressHandler>();

    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver owners;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly IPlayerManager players;

    public BettingFraudProgressHandler(IMessageBroker broker, INetwork network, IObjectManager objectManager,
        IIssueResolver issueResolver, IIssueOwnerResolver owners, IIssueConversationGuard conversationGuard,
        IPlayerManager players)
    {
        this.broker = broker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.owners = owners;
        this.conversationGuard = conversationGuard;
        this.players = players;
        broker.Subscribe<NetworkBettingFraudProgress>(HandleProgress);
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkBettingFraudProgress>(HandleProgress);
    }

    public void SendProgress(Quest quest, ConversationState state)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !owners.TryGetOwnerControllerId(issue, out var controllerId))
        {
            Logger.Warning("Could not send the betting fraud progress of {quest}, its issue or owner is missing", quest.StringId);
            return;
        }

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

    private void HandleProgress(MessagePayload<NetworkBettingFraudProgress> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(
            () => conversationGuard.RunInOrder(
                () => ApplyProgress(data),
                data.IssueOwnerId),
            context: nameof(BettingFraudProgressHandler));
    }

    private void ApplyProgress(NetworkBettingFraudProgress data)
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
        quest._startLog.UpdateCurrentProgress(data.FixedTournamentCount);

        var state = (ConversationState)data.ConversationState;
        if (state == ConversationState.None)
        {
            return;
        }

        // Vanilla's quest opens the thug's after tournament dialog on the next game menu
        quest._currentDirective = Directives.None;
        quest._afterTournamentConversationState = state;
        quest._startTournamentEndConversation = true;
    }
}
