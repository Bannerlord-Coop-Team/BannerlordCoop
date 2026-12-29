using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Behavior = SandBox.Issues.SnareTheWealthyIssueBehavior;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Uses the merchant chosen by the server even if the client's notables are in a different order.</summary>
internal class SnareTheWealthyCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public SnareTheWealthyCreationCaptureStrategy(IObjectManager objects) => this.objects = objects;

    public byte[] Capture(IssueBase issue)
    {
        if (!objects.TryGetIdWithLogging(((Issue)issue)._targetMerchantCharacter.HeroObject, out var id))
            throw new InvalidOperationException("The target merchant has no network identity");
        return Encoding.UTF8.GetBytes(id);
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        if (!objects.TryGetObjectWithLogging<Hero>(Encoding.UTF8.GetString(captured), out var merchant))
            throw new InvalidOperationException("The target merchant is missing");
        return new Issue(issueOwner, merchant.CharacterObject);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        var town = issueOwner.CurrentSettlement;
        if (!issueOwner.IsGangLeader || town?.IsTown != true || town.HasPort || town.Town.Security > 80f)
            return false;
        // Debug give can stage a valid escort even when no merchant meets the natural power and trait rolls.
        var merchant = Campaign.Current.GetCampaignBehavior<Behavior>().GetTargetMerchant(issueOwner) ??
            town.Notables.FirstOrDefault(hero => hero.IsMerchant && hero.CurrentSettlement == town && hero.CanHaveCampaignIssues());
        if (merchant == null || !objects.TryGetIdWithLogging(merchant, out var id)) return false;
        captured = Encoding.UTF8.GetBytes(id);
        return true;
    }
}
