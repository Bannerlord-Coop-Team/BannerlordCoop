using GameInterface.Services.Issues.Framework.Registries;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Server: what each sent troops ending already did, so an ending that threw never repeats it.</summary>
public interface IIssueEndingClaimRegistry
{
    // The issue's claim, taken now if nothing noted anything for it yet
    IssueEndingClaim Get(IssueBase issue);

    // Records entry into troop return before activating companions.
    void NoteTroopReturn(IssueBase issue);

    // Marks the start of the roster transfer, which may throw after moving some troops.
    void NoteTroopTransferStarted(TroopRoster troops);

    // Marks custom, deferred or recovered returns as handled.
    void NoteTroopReturnHandled(IssueBase issue);

    // Keeps the first troop ending sent to the owner, which the owner's journal row ends with
    void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails ending);
}
