using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>The shared troop accept already carries the difficulty, casualties and failure risk.</summary>
internal class LandlordNeedsAccessToVillageCommonsAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();
    public void Apply(IssueBase issue, byte[] captured) { }
}
