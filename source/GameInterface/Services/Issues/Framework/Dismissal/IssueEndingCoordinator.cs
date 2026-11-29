using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>
/// Ends each issue handed over exactly once, step by step, and announces an issue only once the manager no longer holds that issue.
/// </summary>
internal class IssueEndingCoordinator : IIssueEndingCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueEndingCoordinator>();

    private readonly IMessageBroker messageBroker;
    private readonly IIssueOwnershipRegistry ownership;
    private readonly IObjectManager objectManager;
    private readonly IIssueDismisser issueDismisser;
    private readonly IIssueJournalCloser journalCloser;
    private readonly IIssueEndingClaimRegistry claims;
    private readonly IQuestTypeRegistry registry;
    // Issues whose ending threw while they were still in the manager, with their outcome, until the daily retry removes them
    private readonly Dictionary<IssueBase, IssueOutcome> failedEndings = new(ReferenceComparer<IssueBase>.Instance);
    // Troop return and outcome listeners can re-enter the coordinator while an issue is ending.
    private readonly HashSet<IssueBase> activeEndings = new(ReferenceComparer<IssueBase>.Instance);
    // Issues whose outcome has already been published on the broker, collected with the issue
    private readonly ConditionalWeakTable<IssueBase, object> announcedIssues = new();

    public IssueEndingCoordinator(
        IMessageBroker messageBroker,
        IIssueOwnershipRegistry ownership,
        IObjectManager objectManager,
        IIssueDismisser issueDismisser,
        IIssueJournalCloser journalCloser,
        IIssueEndingClaimRegistry claims,
        IQuestTypeRegistry registry)
    {
        this.messageBroker = messageBroker;
        this.ownership = ownership;
        this.objectManager = objectManager;
        this.issueDismisser = issueDismisser;
        this.journalCloser = journalCloser;
        this.claims = claims;
        this.registry = registry;
    }

    public void EndWithoutOwner(IssueBase issue, IssueOutcome outcome)
    {
        // The daily retry finishes an issue whose ending threw, ending the issue again would rerun that ending with another outcome
        if (failedEndings.ContainsKey(issue)) return;
        RunOnce(issue, () =>
        {
            if (issue.IsSolvingWithAlternative) FinishWithoutOwner(issue, outcome, () => DismissTroops(issue));
            else FinishWithoutOwner(issue, outcome, () => DismissQuest(issue));
        });
    }

    public void EndAsOwner(IssueBase issue, IssueOutcome outcome, Action ending, IDisposable owner)
    {
        using (owner)
        {
            if (failedEndings.ContainsKey(issue)) return;
            RunOnce(issue, () =>
            {
                IssueEndingClaim claim = null;
                if (issue.IsSolvingWithAlternative)
                {
                    claim = ReturnTroopsIfStillOut(issue);
                    CancelOpenJournal(issue, claim);
                }
                // SentEnding is read after ending runs, because the troop ending notes it on the claim. A quest ending has no claim and closes as a cancel.
                EndAndAnnounce(issue, outcome, ending,
                    () => journalCloser.CloseJournal(issue, claim?.SentEnding ?? IssueBase.IssueUpdateDetails.IssueCancel));
            });
        }
    }

    public Exception EndAfterThrow(IssueBase issue, IssueOutcome outcome, IDisposable owner, Exception exception)
    {
        if (exception == null || owner == null)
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
            if (!failedEndings.ContainsKey(failed.Key)) continue;

            RunOnce(failed.Key, () =>
                FinishWithoutOwner(failed.Key, failed.Value, () => issueDismisser.ForceRemove(failed.Key)));
        }
    }

    public bool BeforeTroopReturn(IssueBase issue)
    {
        claims.NoteTroopReturn(issue);
        issueDismisser.LeaveBehindDeadCompanions(issue);
        if (!registry.TryGet(issue.GetType(), out var descriptor) || descriptor is not ITroopReturnDescriptor quest) return true;

        return !quest.ReturnTroops(issue);
    }

    public void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails details)
    {
        var isRegisteredTroopEnding = issue.IsSolvingWithAlternative &&
            AlternativeSolutionJournalHandler.IsEnding(details) && registry.IsRegistered(issue.GetType());
        if (!isRegisteredTroopEnding) return;

        claims.NoteSentEnding(issue, details);
        messageBroker.Publish(issue, new AlternativeSolutionEndingObserved(issue, details));
    }

    public void AnnounceIfEnded(IssueBase issue, IssueOutcome outcome, string issueOwnerId = null)
    {
        if (issueDismisser.IsInManager(issue)) return;
        if (!TryClaimAnnouncement(issue)) return;

        messageBroker.Publish(issue, new IssueOutcomeObserved(issue, outcome, issueOwnerId));
    }

    private bool TryClaimAnnouncement(IssueBase issue)
    {
        if (announcedIssues.TryGetValue(issue, out _)) return false;
        announcedIssues.Add(issue, new object());
        return true;
    }

    // With no owner hero left to end them, the issue's unfinished journal rows go
    private void FinishWithoutOwner(IssueBase issue, IssueOutcome outcome, Action ending) =>
        EndAndAnnounce(issue, outcome, ending, () => journalCloser.DropUnfinishedJournal(issue));

    // Clients still holding the issue would ignore the giver's next issue, so they hear once it is out of the manager
    private void EndAndAnnounce(IssueBase issue, IssueOutcome outcome, Action ending, Action closeJournal)
    {
        var hasOwnerId = objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId);
        Step(issue, "Ending {issue} failed", ending);
        if (hasOwnerId) ownership.Remove(issueOwnerId, issue.StringId);
        Step(issue, "Closing the journal of {issue} failed", closeJournal);

        if (issueDismisser.IsInManager(issue))
        {
            Logger.Warning("{issue} is still in the manager, removal will be retried before the next daily tick", issue.StringId);
            failedEndings[issue] = outcome;
            return;
        }

        failedEndings.Remove(issue);
        AnnounceIfEnded(issue, outcome, issueOwnerId);
    }

    // An outcome can throw before return starts, or companion activation can throw before the roster is transferred.
    private IssueEndingClaim ReturnTroopsIfStillOut(IssueBase issue)
    {
        var claim = claims.Get(issue);
        if (claim.ReturnHandled) return claim;

        var returned = !claim.ReturnStarted &&
            Step(issue, "Returning the troops of {issue} failed", () => issueDismisser.ReturnTroops(issue));
        if (!returned && !claim.ReturnHandled && claim.ReturnStarted)
        {
            claims.NoteTroopReturnHandled(issue);
            returned = Step(issue, "Recovering the troops of {issue} failed", () => issueDismisser.ReturnRegularTroops(issue));
        }
        // An ending the owner was already sent carries vanilla's own report of the troops
        if (returned && claim.SentEnding == null) AddTroopsReturnedLog(issue);
        return claim;
    }

    // A throw before vanilla's ending event left the owner's accepted journal row open, so it is cancelled like vanilla's cancel
    private void CancelOpenJournal(IssueBase issue, IssueEndingClaim claim)
    {
        if (claim.SentEnding != null) return;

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

        journalCloser.CancelOwnerJournal(issue);
        issueDismisser.Dismiss(issue);
    }

    private void DismissTroops(IssueBase issue)
    {
        Logger.Information("Dismissing the troops sent for {issue} offered by {owner}, their player is gone", issue.StringId, issue.IssueOwner.StringId);

        AddTroopsReturnedLog(issue);
        // The observed ending also sends the cancel journal.
        NoteSentEnding(issue, IssueBase.IssueUpdateDetails.IssueCancel);
        issueDismisser.Dismiss(issue);
    }

    // A throwing log listener must not keep the owner from hearing the ending
    private void AddTroopsReturnedLog(IssueBase issue) =>
        Step(issue, "Adding the troop return log of {issue} failed", () => journalCloser.AddTroopsReturnedLog(issue));
}
