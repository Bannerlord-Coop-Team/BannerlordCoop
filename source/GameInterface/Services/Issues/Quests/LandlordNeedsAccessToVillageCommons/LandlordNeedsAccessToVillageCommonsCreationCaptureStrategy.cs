using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Keeps the village selected by the server's AfterIssueCreation.</summary>
internal class LandlordNeedsAccessToVillageCommonsCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public LandlordNeedsAccessToVillageCommonsCreationCaptureStrategy(IObjectManager objects)
    {
        this.objects = objects;
    }

    public byte[] Capture(IssueBase issue)
    {
        if (!objects.TryGetIdWithLogging(((Issue)issue)._targetSettlement, out var id))
            throw new InvalidOperationException("The pasture village has no network identity");
        return Encoding.UTF8.GetBytes(id);
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
        if (!objects.TryGetObjectWithLogging<Settlement>(Encoding.UTF8.GetString(captured), out var target))
            throw new InvalidOperationException("The pasture village is missing");
        ((Issue)issue)._targetSettlement = target;
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        var village = issueOwner.CurrentSettlement;
        if (!issueOwner.IsRuralNotable || village?.Village?.Bound?.Town == null) return false;

        var target = village.Village.Bound.BoundVillages.FirstOrDefault(other =>
            other.Settlement != village && !other.Settlement.IsUnderRaid &&
            other.Settlement.Notables.Any(hero => hero.IsHeadman))?.Settlement;
        if (target == null || !objects.TryGetIdWithLogging(target, out var id)) return false;
        captured = Encoding.UTF8.GetBytes(id);
        return true;
    }
}
