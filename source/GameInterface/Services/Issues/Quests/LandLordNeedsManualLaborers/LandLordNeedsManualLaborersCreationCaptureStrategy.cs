using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssue;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

/// <summary>The issue constructor has no random quest-specific fields.</summary>
internal class LandLordNeedsManualLaborersCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public IssueBase CreateIssue(Hero owner, byte[] captured) => new Issue(owner);
    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero owner, out byte[] captured)
    {
        captured = Array.Empty<byte>();
        return ConditionsHold(owner);
    }

    // Vanilla's LandLordNeedsManualLaborersIssueBehavior.ConditionsHold
    private static bool ConditionsHold(Hero owner)
    {
        var village = owner.CurrentSettlement?.Village;
        if (!owner.IsRuralNotable || owner.GetTraitLevel(DefaultTraits.Mercy) > 0 || village == null) return false;

        return village.VillageType == DefaultVillageTypes.IronMine ||
            village.VillageType == DefaultVillageTypes.ClayMine ||
            village.VillageType == DefaultVillageTypes.SaltMine ||
            village.VillageType == DefaultVillageTypes.SilverMine;
    }
}
