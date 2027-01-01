using GameInterface.Services.Kingdoms.Extentions;
using Xunit;

namespace GameInterface.Tests.Services.Kingdoms;

/// <summary>Checks payment when support or the ruler's balance changes after voting.</summary>
public class CoopKingdomElectionTests
{
    [Theory]
    [InlineData(60, 20, 100f, 20)]
    [InlineData(20, 60, 100f, 20)]
    [InlineData(60, 60, 12.75f, 12)]
    [InlineData(60, 60, -5f, 0)]
    public void LimitOverrideCost_ChargesAtMostTheLowerPriceAndAvailableWholeInfluence(
        int finalCost, int confirmedCost, float influence, int expected)
    {
        Assert.Equal(expected, CoopKingdomElection.LimitOverrideCost(finalCost, confirmedCost, influence));
    }
}
