using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>
/// Server: tracks troop returns and endings, and finishes issues whose normal outcome cannot complete.
/// </summary>
internal class IssueEndingCoordinator : IIssueEndingCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueEndingCoordinator>();

    private readonly IMessageBroker messageBroker;
    private readonly IIssueOwnershipRegistry ownership;
    private readonly IObjectManager objectManager;
    private readonly IIssueDismisser issueDismisser;
    private readonly IIssueResolver issues;
    private readonly IIssueJournalCloser journalCloser;
    private readonly IIssueEndingClaimRegistry claims;
    private readonly IQuestTypeRegistry registry;
    private readonly IOutcomeDispatcher outcomes;
    // Issues whose ending threw while they were still in the manager, with their outcome, until the daily retry removes them
    private readonly Dictionary<IssueBase, IssueOutcome> failedEndings = new(ReferenceComparer<IssueBase>.Instance);
    // Troop return and outcome listeners can re-enter the coordinator while an issue is ending.
    private readonly HashSet<IssueBase> activeEndings = new(ReferenceComparer<IssueBase>.Instance);

    public IssueEndingCoordinator(
        IMessageBroker messageBroker,
        IIssueOwnershipRegistry ownership,
        IObjectManager objectManager,
        IIssueDismisser issueDismisser,
        IIssueResolver issues,
        IIssueJournalCloser journalCloser,
        IIssueEndingClaimRegistry claims,
        IQuestTypeRegistry registry,
        IOutcomeDispatcher outcomes)
    {
        this.messageBroker = messageBroker;
        this.ownership = ownership;
        this.objectManager = objectManager;
        this.issueDismisser = issueDismisser;
        this.issues = issues;
        this.journalCloser = journalCloser;
        this.claims = claims;
        this.registry = registry;
        this.outcomes = outcomes;
    }

    public void EndWithoutOwner(IssueBase issue, IssueOutcome outcome)
    {
        // The daily retry finishes an issue whose ending threw, ending the issue again would rerun that ending with another outcome
        if (failedEndings.ContainsKey(issue)) return;
        RunOnce(issue, () =>
        {
            if (issue.IsSolvingWithAlternative)
            {
                AddTroopsReturnedLog(issue);
                FinishWithoutOwner(issue, outcome, () => DismissTroops(issue));
            }
            else
            {
                Step(issue, "Cancelling the journal of {issue} failed", () => journalCloser.CancelOwnerJournal(issue));
                FinishWithoutOwner(issue, outcome, () => DismissQuest(issue));
            }
        });
    }

    public void EndAsOwner(IssueBase issue, IssueOutcome outcome, Action ending, IDisposable owner)
    {
        using (owner)
        {
            if (failedEndings.ContainsKey(issue)) return;
            RunOnce(issue, () =>
            {
                if (issue.IsSolvingWithAlternative)
                {
                    ReturnTroopsIfStillOut(issue);
                    CancelOpenJournal(issue);
                }
                var issueOwnerId = RunEnding(issue, ending);
                // AlternativeSolutionJournalPatch records the update through NoteSentEnding while RunEnding is executing.
                var closeWith = claims.GetSentEnding(issue) ?? IssueBase.IssueUpdateDetails.IssueCancel;
                Step(issue, "Closing the journal of {issue} failed", () => journalCloser.CloseJournal(issue, closeWith));
                AnnounceOrRetry(issue, outcome, issueOwnerId);
            });
        }
    }

    public Exception EndAfterThrow(IssueBase issue, IssueOutcome outcome, IDisposable owner, Exception exception)
    {
        // Without an owner scope vanilla ran outside the framework, so its throw is left alone
        var ownerScopeOpened = owner != null;
        if (exception == null || !ownerScopeOpened)
        {
            owner?.Dispose();
            return exception;
        }

        Logger.Error(exception, "Ending {issue} with {outcome} threw, it is ended without running vanilla's ending again", issue.StringId, outcome);
        // Vanilla's ending got as far as it got, so the issue is only taken out of the manager
        EndAsOwner(issue, outcome, () => issueDismisser.Dismiss(issue), owner);
        return null;
    }

    public void RetryFailedEndings()
    {
        // The ending already ran, so the retry only takes the issue out of the manager
        foreach (var failed in failedEndings.ToArray())
        {
            RunOnce(failed.Key, () =>
                FinishWithoutOwner(failed.Key, failed.Value, () => issueDismisser.ForceRemove(failed.Key)));
        }
    }

    public (TroopReturnDecision Decision, Hero[] Companions) BeforeTroopReturn(IssueBase issue)
    {
        claims.NoteTroopReturn(issue);
        issueDismisser.LeaveBehindDeadCompanions(issue);
        if (!registry.TryGet(issue.GetType(), out var descriptor) || descriptor is not ITroopReturnDescriptor quest)
            return (TroopReturnDecision.RunVanilla, issueDismisser.SentCompanions(issue));

        var party = quest.TroopReturnStrategy.PrepareTroopReturn(issue);
        if (party == null)
        {
            Logger.Warning("Skipping troop return for {issue}: the quest provided no destination party", issue.StringId);
            return (TroopReturnDecision.NoDestination, Array.Empty<Hero>());
        }

        // The quest transfer clears the sent roster, so snapshot the pruned roster first.
        var companions = issueDismisser.SentCompanions(issue);
        claims.NoteTroopReturnHandled(issue);
        issueDismisser.MoveSentTroops(issue, party);
        return (TroopReturnDecision.ReturnedByQuest, companions);
    }

    public void BeforeTroopTransfer(TroopRoster troops) => claims.NoteTroopTransferStarted(troops);

    public void AfterTroopReturn(IssueBase issue, Hero[] companions)
    {
        claims.NoteTroopReturnHandled(issue);
        messageBroker.Publish(issue, new AlternativeTroopsReturned(issue, companions));
    }

    public void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails details)
    {
        var isRegisteredTroopEnding = issue.IsSolvingWithAlternative &&
            AlternativeSolutionEndings.IsTroopEnding(details) && registry.IsRegistered(issue.GetType());
        if (!isRegisteredTroopEnding) return;

        claims.NoteSentEnding(issue, details);
        messageBroker.Publish(issue, new AlternativeSolutionEndingObserved(issue, details));
    }

    // No owner hero is left to end the issue's unfinished journal rows, so they are dropped instead of closed
    private void FinishWithoutOwner(IssueBase issue, IssueOutcome outcome, Action ending)
    {
        var issueOwnerId = RunEnding(issue, ending);
        Step(issue, "Closing the journal of {issue} failed", () => journalCloser.DropUnfinishedJournal(issue));
        AnnounceOrRetry(issue, outcome, issueOwnerId);
    }

    // Returns the giver's id read before the ending clears it, and drops the owner entry only if it still names this issue
    private string RunEnding(IssueBase issue, Action ending)
    {
        var hasOwnerId = objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId);
        Step(issue, "Ending {issue} failed", ending);
        if (hasOwnerId) ownership.Remove(issueOwnerId, issue.StringId);
        return issueOwnerId;
    }

    // The outcome is announced once the manager no longer holds the issue, because a client still holding it would ignore the giver's next issue
    private void AnnounceOrRetry(IssueBase issue, IssueOutcome outcome, string issueOwnerId)
    {
        if (issues.IsInManager(issue))
        {
            Logger.Warning("{issue} is still in the manager, removal will be retried before the next daily tick", issue.StringId);
            failedEndings[issue] = outcome;
            return;
        }

        failedEndings.Remove(issue);
        outcomes.AnnounceIfEnded(issue, outcome, issueOwnerId);
    }

    // Returns the sent troops once, unless vanilla's transfer already started or a quest returned them.
    private void ReturnTroopsIfStillOut(IssueBase issue)
    {
        var state = claims.GetReturnState(issue);
        if (state == TroopReturnState.Handled) return;

        if (state == TroopReturnState.NotStarted)
        {
            var handled = TryHandleTroopReturn(issue);
            if (handled) return;
        }

        // Recover survivors when the return did not mark the transfer as handled.
        claims.NoteTroopReturnHandled(issue);
        var recovered = Step(issue, "Recovering the troops of {issue} failed", () => issueDismisser.ReturnSurvivingTroops(issue));
        if (recovered) AddTroopsReturnedLogUnlessEndingSent(issue);
    }

    // Returns whether the transfer was marked handled, even if a later step threw.
    private bool TryHandleTroopReturn(IssueBase issue)
    {
        var completedWithoutThrow = Step(issue, "Returning the troops of {issue} failed", () => issueDismisser.ReturnTroops(issue));
        // The troop return patches can mark the claim handled inside vanilla's ReturnTroops call.
        if (claims.GetReturnState(issue) != TroopReturnState.Handled) return false;

        if (completedWithoutThrow) AddTroopsReturnedLogUnlessEndingSent(issue);
        return true;
    }

    // An ending the owner was already sent carries vanilla's own report of the troops.
    private void AddTroopsReturnedLogUnlessEndingSent(IssueBase issue)
    {
        if (claims.GetSentEnding(issue) == null) AddTroopsReturnedLog(issue);
    }

    // A throw before vanilla's ending event left the owner's accepted journal row open, so it is cancelled like vanilla's cancel
    private void CancelOpenJournal(IssueBase issue)
    {
        if (claims.GetSentEnding(issue) != null) return;

        Step(issue, "Cancelling the journal of {issue} failed", () => journalCloser.SendCancel(issue));
    }

    // One failing step must not skip the ones after it. True when the step ran through.
    private static bool Step(IssueBase issue, string failure, Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception e)
        {
            Logger.Error(e, failure, issue.StringId);
            return false;
        }
    }

    private void RunOnce(IssueBase issue, Action end)
    {
        var entered = activeEndings.Add(issue);
        if (!entered)
        {
            Logger.Debug("Skipping re-entrant ending for {issue}", issue.StringId);
            return;
        }
        try
        {
            end();
        }
        finally
        {
            activeEndings.Remove(issue);
        }
    }

    private void DismissQuest(IssueBase issue)
    {
        Logger.Information("Dismissing the quest of {issue} offered by {owner}, its player is gone", issue.StringId, issue.IssueOwner.StringId);

        var quest = issue.IssueQuest;
        issueDismisser.Dismiss(issue);

        // Disconnect skips OnFinalize and there may no longer be an owner to run it as.
        if (quest?.IsOngoing != true || !registry.TryGet(issue.GetType(), out var descriptor) ||
            descriptor.QuestSolutionAcceptStrategy is not IQuestHeroAcceptStrategy strategy) return;

        foreach (var hero in strategy.GetCreatedHeroes(quest))
            if (hero.IsAlive) Step(issue, "Removing a hero of {issue} failed", () => KillCharacterAction.ApplyByRemove(hero));

        quest.ClearRelatedFields();
    }

    private void DismissTroops(IssueBase issue)
    {
        Logger.Information("Dismissing the troops sent for {issue} offered by {owner}, their player is gone", issue.StringId, issue.IssueOwner.StringId);

        // NoteSentEnding publishes AlternativeSolutionEndingObserved, whose handler sends the owner the cancel journal
        NoteSentEnding(issue, IssueBase.IssueUpdateDetails.IssueCancel);
        issueDismisser.Dismiss(issue);
    }

    // A throwing log listener must not keep the owner from hearing the ending
    private void AddTroopsReturnedLog(IssueBase issue) =>
        Step(issue, "Adding the troop return log of {issue} failed", () => journalCloser.AddTroopsReturnedLog(issue));
}
