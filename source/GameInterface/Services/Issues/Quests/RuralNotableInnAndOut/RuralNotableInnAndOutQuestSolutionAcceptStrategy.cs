using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// The quest rolls nothing when it is accepted, and the shared accept already carries its due time.
/// </summary>
internal class RuralNotableInnAndOutQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured)
    {
    }
}
