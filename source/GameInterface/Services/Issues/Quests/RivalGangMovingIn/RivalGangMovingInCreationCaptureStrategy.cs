using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using SandBox.Issues;
using System;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>The rival depends on the order and availability of the town's notables.</summary>
internal sealed class RivalGangMovingInCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public RivalGangMovingInCreationCaptureStrategy(IObjectManager objects) => this.objects = objects;

    public byte[] Capture(IssueBase issue)
    {
        if (!objects.TryGetIdWithLogging(((Issue)issue).RivalGangLeader, out var id))
            throw new InvalidOperationException("The rival gang leader has no network id.");
        return Encoding.UTF8.GetBytes(id);
    }

    public IssueBase CreateIssue(Hero owner, byte[] captured)
    {
        if (captured == null || captured.Length == 0 ||
            !objects.TryGetObjectWithLogging<Hero>(Encoding.UTF8.GetString(captured), out var rival))
            throw new InvalidOperationException("The rival gang leader is missing.");
        return new Issue(owner, rival);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero owner, out byte[] captured)
    {
        captured = null;
        if (!owner.IsGangLeader || owner.CurrentSettlement?.IsTown != true) return false;
        var rival = Campaign.Current.GetCampaignBehavior<RivalGangMovingInIssueBehavior>().GetRivalGangLeader(owner);
        if (rival == null || !objects.TryGetIdWithLogging(rival, out var id)) return false;
        captured = Encoding.UTF8.GetBytes(id);
        return true;
    }
}
