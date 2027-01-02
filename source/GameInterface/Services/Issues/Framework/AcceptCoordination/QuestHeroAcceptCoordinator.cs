using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>Pauses the owner's offer and replays its constructor with the server's registered heroes.</summary>
internal sealed class QuestHeroAcceptCoordinator : IQuestHeroAcceptCoordinator, IDisposable
{
    private const int OfferTimeoutSeconds = 15;
    private static readonly ILogger Logger = LogManager.GetLogger<QuestHeroAcceptCoordinator>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueConversationGuard conversation;
    // Replies identify the issue, so an abandoned request still owns its reply until it arrives.
    private readonly HashSet<(string GiverId, string IssueId)> abandoned = new();
    private (string GiverId, string IssueId, Hero Giver, object Token) pending;
    private Queue<Hero> questHeroes;

    // Campaign time can be paused throughout the offer.
    internal Action<TimeSpan, Action> Schedule = (delay, action) =>
        Task.Delay(delay).ContinueWith(_ => GameThread.EnqueueSafe(action, context: nameof(QuestHeroAcceptCoordinator)));

    public QuestHeroAcceptCoordinator(IMessageBroker messageBroker, INetwork network, IObjectManager objects,
        IIssueConversationGuard conversation)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objects = objects;
        this.conversation = conversation;
    }

    public void Dispose() => pending = default;

    public void Request(IssueBase issue, string giverId)
    {
        if (pending.Giver != null) return;

        var issueId = issue.StringId;
        if (abandoned.Contains((giverId, issueId)))
        {
            conversation.EndUnavailableAccept(issue.IssueOwner);
            return;
        }

        var difficulty = Campaign.Current.Models.IssueModel.GetIssueDifficultyMultiplier();
        var token = new object();
        pending = (giverId, issueId, issue.IssueOwner, token);
        Schedule(TimeSpan.FromSeconds(OfferTimeoutSeconds), () =>
        {
            if (pending.Token != token) return;
            Logger.Warning("Timed out waiting for quest heroes from {giver} for {issue}", giverId, issueId);
            Abandon();
        });

        conversation.PauseOffer(issue.IssueOwner);
        network.SendAll(new RequestQuestSolutionAccept(giverId, issueId, difficulty, Array.Empty<byte>()));
    }

    public bool TryTakeQuestHero(out Hero hero)
    {
        // An extra call during replay must fail rather than create an unregistered hero.
        hero = questHeroes?.Dequeue();
        return hero != null;
    }

    public void StartWithServerHeroes(IssueBase issue, IQuestHeroAcceptStrategy strategy, NetworkQuestSolutionAccepted data)
    {
        if (issue.IssueQuest != null) return;

        var giver = TakeOffer(data.IssueOwnerId, data.IssueId);
        if (giver == null)
        {
            Logger.Warning("No pending offer from {giver} for {issue}, cancelling", data.IssueOwnerId, data.IssueId);
            Cancel(data.IssueOwnerId, data.IssueId, null);
            return;
        }

        if (!TryResolveHeroes(data.CreatedHeroIds, out var heroes))
        {
            Logger.Warning("Missing quest heroes from {giver} for {issue}, cancelling", data.IssueOwnerId, data.IssueId);
            Cancel(data.IssueOwnerId, data.IssueId, giver);
            return;
        }

        var resumed = false;
        try
        {
            using (new AllowedThread())
            using (new IssueDifficultyOverride(data.DifficultyMultiplier))
            {
                questHeroes = heroes;
                issue.StartIssueWithQuest();
                if (heroes.Count != 0)
                    throw new InvalidOperationException("The quest did not use all of the server's heroes.");
                questHeroes = null;

                strategy.Apply(issue, data.Captured);
                if (data.HasQuestDueTime)
                    issue.IssueQuest.ChangeQuestDueTime(new CampaignTime(data.QuestDueTimeTicks));
            }

            // Resume with patches live so the owner's start journal reaches the server.
            conversation.ResumeOffer(giver);
            resumed = true;
        }
        finally
        {
            questHeroes = null;
            if (!resumed) Cancel(data.IssueOwnerId, data.IssueId, giver);
        }

        messageBroker.Publish(this, new QuestSolutionAcceptedOnClient(issue, data.ControllerId));
    }

    private bool TryResolveHeroes(string[] ids, out Queue<Hero> heroes)
    {
        heroes = new Queue<Hero>();
        if (ids == null || ids.Length == 0) return false;
        foreach (var id in ids)
        {
            if (!objects.TryGetObjectWithLogging<Hero>(id, out var hero)) return false;
            heroes.Enqueue(hero);
        }
        return true;
    }

    private Hero TakeOffer(string giverId, string issueId)
    {
        if (pending.GiverId != giverId || pending.IssueId != issueId) return null;

        var giver = pending.Giver;
        pending = default;
        return giver;
    }

    public void Abandon()
    {
        if (pending.Giver == null) return;
        var (giverId, issueId, _, _) = pending;
        abandoned.Add((giverId, issueId));
        // Cancel follows the request on the ordered channel even if its answer never comes.
        Cancel(giverId, issueId, TakeOffer(giverId, issueId));
    }

    public bool ConsumeAbandoned(string giverId, string issueId) => abandoned.Remove((giverId, issueId));

    public bool TryReject(string giverId, string issueId)
    {
        if (ConsumeAbandoned(giverId, issueId)) return true;
        var giver = TakeOffer(giverId, issueId);
        if (giver == null) return false;

        conversation.CloseOffer(giver);
        return true;
    }

    public void CancelMissingOffer(string giverId, string issueId)
    {
        Logger.Warning("Could not resolve the offer from {giver} for {issue}, cancelling", giverId, issueId);
        Cancel(giverId, issueId, TakeOffer(giverId, issueId));
    }

    private void Cancel(string giverId, string issueId, Hero giver)
    {
        try
        {
            network.SendAll(new RequestQuestOutcome(giverId, issueId, IssueOutcome.QuestCancel));
        }
        finally
        {
            if (giver != null) conversation.CloseOffer(giver);
        }
    }
}
