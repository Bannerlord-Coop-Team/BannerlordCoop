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

    private readonly ConditionalWeakTable<TroopRoster, IssueEndingClaim> returningRosters = new();

    public IssueEndingClaim Get(IssueBase issue) => claims.GetValue(issue, _ => new IssueEndingClaim());

    public void NoteTroopReturn(IssueBase issue)
    {
        var claim = Get(issue);
        claim.ReturnStarted = true;
        if (issue.AlternativeSolutionSentTroops is { } troops)
            returningRosters.GetValue(troops, _ => claim);
    }

    public void NoteTroopTransferStarted(TroopRoster troops)
    {
        if (returningRosters.TryGetValue(troops, out var claim)) claim.ReturnHandled = true;
    }

    public void NoteTroopReturnHandled(IssueBase issue) => Get(issue).ReturnHandled = true;

    public void NoteSentEnding(IssueBase issue, IssueBase.IssueUpdateDetails ending) => Get(issue).SentEnding ??= ending;
}
