using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using Helpers;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.LogEntries;

namespace GameInterface.Services.Issues.Framework.Finalization;

public readonly struct AlternativeSolutionEndingObserved : IEvent
{
    public readonly IssueBase Issue;
    public readonly IssueBase.IssueUpdateDetails Ending;

    public AlternativeSolutionEndingObserved(IssueBase issue, IssueBase.IssueUpdateDetails ending)
    {
        Issue = issue;
        Ending = ending;
    }
}

/// <summary>Replays the owner's authoritative alternative acceptance and ending journals.</summary>
internal class AlternativeSolutionJournalHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueResolver resolver;
    private readonly IIssueOwnerResolver owners;
    private readonly IControllerIdProvider controller;
    private readonly IIssueJournalPeerCache journalPeers;
    private readonly IIssueConversationGuard conversationGuard;

    public AlternativeSolutionJournalHandler(IMessageBroker broker, INetwork network, IObjectManager objects,
        IIssueResolver resolver, IIssueOwnerResolver owners,
        IControllerIdProvider controller, IIssueJournalPeerCache journalPeers,
        IIssueConversationGuard conversationGuard)
    {
        this.broker = broker;
        this.network = network;
        this.objects = objects;
        this.resolver = resolver;
        this.owners = owners;
        this.controller = controller;
        this.journalPeers = journalPeers;
        this.conversationGuard = conversationGuard;
        broker.Subscribe<AlternativeSolutionEndingObserved>(HandleObserved);
        broker.Subscribe<NetworkAlternativeSolutionJournal>(HandleJournal);
    }

    // The sent troops endings whose journal this handler replays to the owner
    internal static bool IsTroopEnding(IssueBase.IssueUpdateDetails ending) =>
        ending == IssueBase.IssueUpdateDetails.SentTroopsFinishedQuest ||
        ending == IssueBase.IssueUpdateDetails.SentTroopsFailedQuest ||
        ending == IssueBase.IssueUpdateDetails.IssueCancel;

    public void Dispose()
    {
        broker.Unsubscribe<AlternativeSolutionEndingObserved>(HandleObserved);
        broker.Unsubscribe<NetworkAlternativeSolutionJournal>(HandleJournal);
    }

    private void HandleObserved(MessagePayload<AlternativeSolutionEndingObserved> payload)
    {
        if (ModInformation.IsClient) return;
        var issue = payload.What.Issue;
        if (!objects.TryGetIdWithLogging(issue.IssueOwner, out var giverId)) return;
        var report = issue.JournalEntries.LastOrDefault()?.LogText;
        // Vanilla failure binds the companion globally instead of saving it on the report.
        if (payload.What.Ending == IssueBase.IssueUpdateDetails.SentTroopsFailedQuest &&
            report != null && issue.AlternativeSolutionHero != null)
            StringHelpers.SetCharacterProperties("COMPANION", issue.AlternativeSolutionHero.CharacterObject, report);
        if (!journalPeers.TryGetRecipient(issue, giverId, out var peer)) return;

        var entries = issue.JournalEntries.Select(log => new IssueJournalEntry(log)).ToArray();
        network.Send(peer, new NetworkAlternativeSolutionJournal(giverId, issue.StringId, payload.What.Ending, entries));
    }

    private void HandleJournal(MessagePayload<NetworkAlternativeSolutionJournal> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;
        var isAcceptance = data.Ending == IssueBase.IssueUpdateDetails.PlayerSentTroopsToQuest;
        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            var isReplayedJournal = isAcceptance || IsTroopEnding(data.Ending);
            if (!isReplayedJournal) return;
            if (!resolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _)) return;
            if (!issue.IsSolvingWithAlternative) return;
            if (!owners.TryGetOwnerControllerId(issue, out var owner) || owner != controller.ControllerId) return;

            using (new AllowedThread())
            {
                issue._journalEntries.Clear();
                foreach (var entry in data.Entries ?? Array.Empty<IssueJournalEntry>())
                    issue._journalEntries.Add(entry.ToJournalLog());
                if (isAcceptance)
                {
                    var archive = Campaign.Current.LogEntryHistory.FindLastGameActionLog(
                        (JournalLogEntry entry) => entry.IsRelatedTo(issue));
                    archive?.Update(issue.JournalEntries, data.Ending);
                }
                else
                    CampaignEventDispatcher.Instance.OnIssueUpdated(issue, data.Ending,
                        data.Ending == IssueBase.IssueUpdateDetails.IssueCancel && !issue.IsTriedToSolveBefore
                            ? null
                            : Hero.MainHero);
            }
        }, data.IssueOwnerId), context: nameof(AlternativeSolutionJournalHandler));
    }
}
