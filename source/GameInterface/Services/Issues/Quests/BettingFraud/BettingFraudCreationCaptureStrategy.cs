using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudIssue;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>Betting Fraud rolls nothing when it is created, so there is nothing to carry.</summary>
internal class BettingFraudCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);
    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = Array.Empty<byte>();
        return issueOwner.CurrentSettlement?.Town != null;
    }
}
