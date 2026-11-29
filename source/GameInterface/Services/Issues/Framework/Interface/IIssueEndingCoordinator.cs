using GameInterface.Services.Issues.Framework.Finalization;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Server: ends an issue without its vanilla outcome once, and announces it once it is out of the manager.</summary>
public interface IIssueEndingCoordinator
{
    // Ends the issue of a player who is gone without any vanilla outcome and drops its unfinished journal rows.
    // Each step runs even when one before it threw.
    void EndWithoutOwner(IssueBase issue, IssueOutcome outcome);

    // Runs ending inside the owner scope the caller opened, then disposes it. Sent troops whose return or ending
    // never ran come back and the owner's open row ends as a cancel. Each step runs even when one before it threw.
    void EndAsOwner(IssueBase issue, IssueOutcome outcome, Action ending, IDisposable owner);

    // Ends a cancel or troop completion that threw inside the owner's scope without running vanilla again, see EndAsOwner.
    // Disposes owner and returns exception unchanged when nothing threw or no owner scope was opened; returns null once handled.
    Exception EndAfterThrow(IssueBase issue, IssueOutcome outcome, IDisposable owner, Exception exception);

    // Retries previously failed endings before vanilla processes today's issues.
    void RetryFailedEndings();

    // Tracks the return, drops companions whose death already ran and lets a quest replace the native return.
    bool BeforeTroopReturn(IssueBase issue);

    // Records the first troop ending on the issue's claim and publishes AlternativeSolutionEndingObserved for registered alternative issues
    void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails details);

    // Publishes IssueOutcomeObserved once the issue has left the manager, claiming it so no path publishes it twice
    void AnnounceIfEnded(IssueBase issue, IssueOutcome outcome, string issueOwnerId = null);
}
