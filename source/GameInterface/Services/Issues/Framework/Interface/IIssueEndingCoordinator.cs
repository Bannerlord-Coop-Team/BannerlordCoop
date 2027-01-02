using GameInterface.Services.Issues.Framework.Finalization;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Whether vanilla should run, a quest returned the troops, or there was no destination.</summary>
public enum TroopReturnDecision
{
    RunVanilla,
    ReturnedByQuest,
    NoDestination,
}

/// <summary>Server: tracks troop returns and endings, and finishes issues whose normal outcome cannot complete.</summary>
public interface IIssueEndingCoordinator
{
    // Ends the issue without a vanilla outcome. At startup a saved journal owner can still receive the cancellation.
    // Each step runs even when one before it threw.
    void EndWithoutOwner(IssueBase issue, IssueOutcome outcome, bool atStartup = false);

    // Runs ending inside the owner scope the caller opened, then disposes it. Sent troops whose return or ending
    // never ran come back and the owner's open row ends as a cancel. Each step runs even when one before it threw.
    void EndAsOwner(IssueBase issue, IssueOutcome outcome, Action ending, IDisposable owner);

    // Ends a cancel or troop completion that threw inside the owner's scope without running vanilla again, see EndAsOwner.
    // Disposes owner and returns exception unchanged when nothing threw or no owner scope was opened; returns null once handled.
    Exception EndAfterThrow(IssueBase issue, IssueOutcome outcome, IDisposable owner, Exception exception);

    // Retries previously failed endings before vanilla processes today's issues.
    void RetryFailedEndings();

    // Tracks the return, captures surviving companions and lets a quest replace the native return.
    (TroopReturnDecision Decision, Hero[] Companions) BeforeTroopReturn(IssueBase issue);

    // Marks the native roster transfer before any troop can move.
    void BeforeTroopTransfer(TroopRoster troops);

    // Marks a completed return and notifies quest handlers.
    void AfterTroopReturn(IssueBase issue, Hero[] companions);

    // Records the first troop ending on the issue's claim and publishes AlternativeSolutionEndingObserved for registered alternative issues
    void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails details);
}
