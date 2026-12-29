using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Vanilla checks the selected roster. The framework carries difficulty, risk, companion and return time.</summary>
internal sealed class FamilyFeudAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured) { }
}
