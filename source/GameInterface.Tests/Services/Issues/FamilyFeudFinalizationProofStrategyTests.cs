using GameInterface.Services.Issues.Quests.FamilyFeud;
using Xunit;
using static GameInterface.Services.Issues.Quests.FamilyFeud.FamilyFeudBranch;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Exercise overlapping mission flags, including a spectator whose culprit defeats the notable.</summary>
public class FamilyFeudFinalizationProofStrategyTests
{
    [Theory]
    [InlineData((byte)(OwnerKnockedOut | CulpritDead | Betrayed), (byte)OwnerKnockedOut)]
    [InlineData((byte)(CulpritDead | NotableKnockedDown), (byte)CulpritDead)]
    [InlineData((byte)(Betrayed | NotableKnockedDown), (byte)NotableKnockedDown)]
    [InlineData((byte)Persuaded, (byte)Persuaded)]
    [InlineData((byte)None, (byte)None)]
    public void MissionEndRespectsVanillaPrecedence(byte facts, byte expected)
    {
        Assert.Equal((FamilyFeudBranch)expected, FamilyFeudFinalizationProofStrategy.MissionResult((FamilyFeudBranch)facts));
    }
}
