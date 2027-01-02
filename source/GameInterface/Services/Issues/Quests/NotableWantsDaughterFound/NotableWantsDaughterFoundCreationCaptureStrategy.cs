using GameInterface.Services.Issues.Framework.Interface;
using Helpers;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>The issue only takes a giver. The village and both heroes are chosen at acceptance.</summary>
internal sealed class NotableWantsDaughterFoundCreationCaptureStrategy : ICreationCaptureStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured) => new Issue(issueOwner);

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = Array.Empty<byte>();
        var settlement = issueOwner.CurrentSettlement;
        var village = settlement?.Village;
        return issueOwner.IsRuralNotable && village?.Bound != null &&
            village.Bound.BoundVillages.Any(other => other != village) &&
            CharacterHelper.GetRandomCompanionTemplateWithPredicate(c => c.IsFemale && c.Culture == settlement.Culture) != null &&
            settlement.Culture.NotableTemplates.Any(c => c.Occupation == Occupation.GangLeader && !c.IsFemale);
    }
}
