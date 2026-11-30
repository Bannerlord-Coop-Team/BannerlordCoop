using GameInterface.Services.Issues.Framework.Interface;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.Registries;

/// <summary>Holds one troop ending claim per issue for the issue's lifetime.</summary>
internal class IssueEndingClaimRegistry : IIssueEndingClaimRegistry
{
    // One claim per issue whose troop ending started, collected with the issue
    private readonly ConditionalWeakTable<IssueBase, IssueEndingClaim> claims = new();

    // Maps the native source roster to its claim until transfer starts or the return is handled.
    private readonly ConditionalWeakTable<TroopRoster, IssueEndingClaim> returningRosters = new();

    public TroopReturnState GetReturnState(IssueBase issue) =>
        claims.TryGetValue(issue, out var claim) ? claim.ReturnState : TroopReturnState.NotStarted;

    public IssueBase.IssueUpdateDetails? GetSentEnding(IssueBase issue) =>
        claims.TryGetValue(issue, out var claim) ? claim.SentEnding : null;

    public void NoteTroopReturn(IssueBase issue)
    {
        var claim = Claim(issue);
        if (claim.ReturnState == TroopReturnState.Handled) return;

        claim.ReturnState = TroopReturnState.Activating;
        var roster = issue.AlternativeSolutionSentTroops;
        returningRosters.Remove(roster);
        returningRosters.Add(roster, claim);
    }

    public void NoteTroopTransferStarted(TroopRoster troops)
    {
        if (!returningRosters.TryGetValue(troops, out var claim)) return;

        claim.ReturnState = TroopReturnState.Handled;
        returningRosters.Remove(troops);
    }

    public void NoteTroopReturnHandled(IssueBase issue)
    {
        Claim(issue).ReturnState = TroopReturnState.Handled;
        returningRosters.Remove(issue.AlternativeSolutionSentTroops);
    }

    public void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails ending) => Claim(issue).SentEnding ??= ending;

    private IssueEndingClaim Claim(IssueBase issue) => claims.GetValue(issue, _ => new IssueEndingClaim());
}
