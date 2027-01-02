using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

/// <summary>The alternative solution only sends troops away, which the framework already syncs.</summary>
internal class LandLordNeedsManualLaborersAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public void Apply(IssueBase issue, byte[] captured) { }
}
