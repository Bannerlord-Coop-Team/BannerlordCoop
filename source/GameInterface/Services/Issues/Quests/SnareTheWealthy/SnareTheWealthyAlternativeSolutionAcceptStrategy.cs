using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>The shared troop accept carries the difficulty, companion and tier-checked roster.</summary>
internal class SnareTheWealthyAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public void Apply(IssueBase issue, byte[] captured) { }
}
