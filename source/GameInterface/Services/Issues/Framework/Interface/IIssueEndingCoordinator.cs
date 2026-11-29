using GameInterface.Services.Issues.Framework.Finalization;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Server: ends an issue without its vanilla outcome once, and announces it once it is out of the manager.</summary>
public interface IIssueEndingCoordinator
{
    // Ends the issue of a player who is gone without any vanilla outcome and drops its unfinished journal rows.
    // Each step runs even when one before it threw.
    void EndWithoutOwner(IssueBase issue, IssueOutcome outcome, bool announce);

    // Runs ending inside the owner scope the caller opened, then disposes it. Sent troops whose return or ending
    // never ran come back and the owner's open row ends as a cancel. Each step runs even when one before it threw.
    void EndAsOwner(IssueBase issue, IssueOutcome outcome, Action ending, IDisposable owner);

    // Ends a cancel or troop completion that threw inside the owner's scope without running vanilla again, see EndAsOwner.
    // Disposes owner and returns exception unchanged when nothing threw or no owner scope was opened; returns null once handled.
    Exception EndAfterThrow(IssueBase issue, IssueOutcome outcome, IDisposable owner, Exception exception);

    // Daily tick: captures the failed endings already queued before vanilla's DailyTick runs so new failures wait for the next tick
    IReadOnlyList<KeyValuePair<IssueBase, IssueOutcome>> SnapshotFailedEndings();

    // Daily tick: tries again to take every issue whose ending threw out of the manager, deactivating it if that throws
    void RetryFailedEndings();

    // Daily tick: retries only the failed endings captured before vanilla's DailyTick ran
    void RetryFailedEndings(IReadOnlyList<KeyValuePair<IssueBase, IssueOutcome>> candidates);

    // Before every server troop return, notes the return on the issue's claim so an ending never returns the troops again,
    // leaves behind sent companions whose death already ran, and returns whether vanilla's troop return should still run
    bool BeforeTroopReturn(IssueBase issue);

    // Records the first troop ending on the issue's claim and publishes AlternativeSolutionEndingObserved for registered alternative issues
    void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails details);

    // Publishes IssueOutcomeObserved once the issue has left the manager, claiming it so no path publishes it twice
    void AnnounceIfEnded(IssueBase issue, IssueOutcome outcome, string issueOwnerId = null);

    // Publishes IssueOutcomeObserved when the issue already left the manager, or queues issue-only removal on the next
    // daily tick when the issue stayed attached after its quest finalized
    void AnnounceOrQueueIssueRemoval(IssueBase issue, IssueOutcome outcome);
}
