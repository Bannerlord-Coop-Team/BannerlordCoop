using Missions.Agents.Handlers;
using Xunit;
using static Missions.Agents.Handlers.MovementDistanceBands;

namespace Coop.Tests.Missions.Agents;

public class MovementDistanceBandsTests
{
    [Fact]
    public void UnknownFocus_IsNear()
    {
        Assert.Equal(Near, Classify(null, 0f, Far));
    }

    [Theory]
    [InlineData(10f, Near)]
    [InlineData(50f, Mid)]
    [InlineData(200f, Far)]
    public void StationaryAgents_BandByDistance(float distance, byte expected)
    {
        Assert.Equal(expected, Classify(distance, 0f, Mid));
    }

    [Fact]
    public void LeavingNear_NeedsHysteresisPastTheEdge()
    {
        Assert.Equal(Near, Classify(NearDistance + 2f, 0f, Near));
        Assert.Equal(Mid, Classify(NearDistance + Hysteresis + 1f, 0f, Near));
    }

    [Fact]
    public void LeavingFar_NeedsHysteresisInsideTheEdge()
    {
        Assert.Equal(Far, Classify(FarDistance - 2f, 0f, Far));
        Assert.Equal(Mid, Classify(FarDistance - Hysteresis - 1f, 0f, Far));
    }

    [Fact]
    public void ClosingCavalry_IsPromotedBeforeArriving()
    {
        // 90 m away is Far when still, but a 12 m/s charge closes past 75 m within the lookahead.
        Assert.Equal(Far, Classify(90f, 0f, Far));
        Assert.Equal(Mid, Classify(90f, 30f, Far));
    }

    [Fact]
    public void Intervals_NearUnlimited_MountsFloorAt20Hz()
    {
        Assert.Equal(0f, GetMinimumInterval(Near, isMount: false));
        Assert.Equal(MidIntervalSeconds, GetMinimumInterval(Mid, isMount: false));
        Assert.Equal(FarIntervalSeconds, GetMinimumInterval(Far, isMount: false));
        Assert.Equal(MountFarIntervalSeconds, GetMinimumInterval(Far, isMount: true));
    }
}
