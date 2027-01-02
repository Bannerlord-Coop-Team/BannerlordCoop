using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>The shared troop solution carries the skill, failure risk and return date.</summary>
internal sealed class TheSpyPartyAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public void Apply(IssueBase issue, byte[] captured) { }
}
