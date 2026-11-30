using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>How far the troop return got before a possibly throwing game callback.</summary>
public enum TroopReturnState
{
    NotStarted,
    // Companion activation started before the roster transfer.
    Activating,
    // The transfer started or vanilla queued it, so recovery must not add the same troops again.
    Handled,
}

/// <summary>Server: what each sent troops ending already did, so an ending that threw never repeats it.</summary>
public interface IIssueEndingClaimRegistry
{
    // How far the issue's troop return got, read again after any call the patches can mark it in
    TroopReturnState GetReturnState(IssueBase issue);

    // The first troop ending sent to the owner, or null when none was sent
    IssueBase.IssueUpdateDetails? GetSentEnding(IssueBase issue);

    // Records entry into troop return before activating companions.
    void NoteTroopReturn(IssueBase issue);

    // Marks the start of the roster transfer, which may throw after moving some troops.
    void NoteTroopTransferStarted(TroopRoster troops);

    // Marks custom, deferred or recovered returns as handled.
    void NoteTroopReturnHandled(IssueBase issue);

    // Keeps the first troop ending sent to the owner, which the owner's journal row ends with
    void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails ending);
}
