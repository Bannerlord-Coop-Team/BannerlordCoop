using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.IO;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = TaleWorlds.CampaignSystem.Issues.NearbyBanditBaseIssueBehavior.NearbyBanditBaseIssue;

namespace GameInterface.Services.Issues.Quests.NearbyBanditBase;

internal class NearbyBanditBaseCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objectManager;

    public NearbyBanditBaseCreationCaptureStrategy(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public byte[] Capture(IssueBase issue)
    {
        if (!objectManager.TryGetIdWithLogging(((Issue)issue).TargetHideout, out var hideoutId))
        {
            throw new InvalidOperationException("The bandit base issue's target hideout has no network identity");
        }

        return Encoding.UTF8.GetBytes(hideoutId);
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        if (!objectManager.TryGetObjectWithLogging<Settlement>(Encoding.UTF8.GetString(captured), out var hideout))
        {
            throw new InvalidDataException("The bandit base issue's target hideout is missing");
        }

        return new Issue(issueOwner, hideout);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;

        var village = issueOwner.CurrentSettlement;
        if (!issueOwner.IsHeadman || village == null || !village.IsVillage)
        {
            return false;
        }

        var hideout = Campaign.Current.AllHideouts
            .Where(candidate => candidate.IsInfested)
            .OrderBy(candidate => candidate.Settlement.Position.ToVec2().DistanceSquared(village.Position.ToVec2()))
            .FirstOrDefault();
        if (hideout == null || !objectManager.TryGetIdWithLogging(hideout.Settlement, out var hideoutId))
        {
            return false;
        }

        captured = Encoding.UTF8.GetBytes(hideoutId);
        return true;
    }
}
