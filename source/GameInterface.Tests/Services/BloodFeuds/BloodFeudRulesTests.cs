using GameInterface.Services.BloodFeuds;
using GameInterface.Services.BloodFeuds.Data;
using Xunit;

namespace GameInterface.Tests.Services.BloodFeuds;

public class BloodFeudRulesTests
{
    private readonly BloodFeudRules rules = new();

    [Theory]
    [InlineData(true, 100, 5, 1f)]
    [InlineData(false, 0, 0, 0f)]
    [InlineData(false, -100, 0, 0.3f)]
    [InlineData(false, -100, 2, 0.2f)]
    [InlineData(false, -40, 2, 0.02f)]
    [InlineData(false, -40, -2, 0f)]
    public void PlayerExecutionChance_MatchesVanilla(bool hasBloodFeud, int relation, int mercy, float expected)
    {
        Assert.Equal(expected, rules.PlayerExecutionChance(hasBloodFeud, relation, mercy), 4);
    }

    [Theory]
    // A feud ramps the chance up over ten days of captivity
    [InlineData(true, 0f, 0, 0, 0f)]
    [InlineData(true, 5f, 0, 0, 0.25f)]
    [InlineData(true, 20f, 100, 5, 1f)]
    [InlineData(false, 30f, -49, 0, 0f)]
    [InlineData(false, 30f, -50, 0, 0.15f)]
    [InlineData(false, 30f, -100, 1, 0.25f)]
    public void PlayerClanMemberExecutionChance_MatchesVanilla(bool hasBloodFeud, float captivityDays, int relation, int mercy, float expected)
    {
        Assert.Equal(expected, rules.PlayerClanMemberExecutionChance(hasBloodFeud, captivityDays, relation, mercy), 4);
    }

    [Theory]
    [InlineData(1, 2, 55000)]
    [InlineData(2, 1, 5000)]
    [InlineData(0, 3, 155000)]
    public void BloodMoney_ChargesForEachExecutionTheClanIsBehind(int executionsDone, int executionsReceived, int expected)
    {
        var feud = new BloodFeudData { HasBloodFeud = true, ExecutionsDoneCount = executionsDone, ExecutionsReceivedCount = executionsReceived };

        Assert.Equal(expected, rules.BloodMoney(feud));
    }
}
