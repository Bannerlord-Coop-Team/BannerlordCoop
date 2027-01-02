using GameInterface.Services.Issues.Framework.Interface;
using SandBox.Issues;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssue;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// The issue reads its town and board game from the giver's village, so there is nothing to capture for the clients.
/// </summary>
internal class RuralNotableInnAndOutCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;

        // Vanilla's check reads the bound town without a null check
        if (issueOwner.CurrentSettlement?.Village?.Bound == null)
        {
            return false;
        }

        var behavior = Campaign.Current.GetCampaignBehavior<RuralNotableInnAndOutIssueBehavior>();
        if (behavior == null || !behavior.ConditionsHold(issueOwner))
        {
            return false;
        }

        captured = Array.Empty<byte>();
        return true;
    }
}
