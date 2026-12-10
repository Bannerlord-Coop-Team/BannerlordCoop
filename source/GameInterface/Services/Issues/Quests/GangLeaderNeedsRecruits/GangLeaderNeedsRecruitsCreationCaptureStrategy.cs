using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssue;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// The issue constructor rolls nothing. Debug givers must be gang leaders in a settlement, because the quest start
/// log and the companion start log read the giver's settlement.
/// </summary>
internal class GangLeaderNeedsRecruitsCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = Array.Empty<byte>();
        return issueOwner.IsGangLeader && issueOwner.CurrentSettlement != null;
    }
}
