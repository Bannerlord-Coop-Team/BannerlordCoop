using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// Sending a companion takes a player with 1000 denars. Vanilla only checks for them and never takes them.
/// </summary>
internal class RuralNotableInnAndOutAlternativeSolutionAcceptStrategy : IAlternativeSolutionAcceptStrategy, IAlternativeSolutionAcceptPrecondition
{
    // A literal in vanilla's AlternativeSolutionCondition
    private const int RequiredGold = 1000;

    public bool CanAccept(IssueBase issue, Hero playerHero) => playerHero.Gold >= RequiredGold;

    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured)
    {
    }
}
