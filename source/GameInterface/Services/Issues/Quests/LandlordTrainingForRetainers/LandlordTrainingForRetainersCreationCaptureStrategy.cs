using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// The issue rolls nothing when it is created, so there is nothing to capture for the clients.
/// </summary>
internal class LandlordTrainingForRetainersCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;

        // Vanilla's check reads the village's main product without a null check
        if (issueOwner.CurrentSettlement?.Village?.VillageType == null)
        {
            return false;
        }

        var behavior = Campaign.Current.GetCampaignBehavior<LandlordTrainingForRetainersIssueBehavior>();
        if (behavior == null || !behavior.ConditionsHold(issueOwner))
        {
            return false;
        }

        captured = Array.Empty<byte>();
        return true;
    }
}
