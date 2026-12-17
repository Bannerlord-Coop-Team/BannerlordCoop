using Missions.Agents.Handlers;
using Xunit;
using static Missions.Agents.Handlers.MovementDistanceBands;

namespace Coop.Tests.Missions.Agents;

public class MovementDistanceBandsTests
{
    private readonly MovementDistanceBands bands = new MovementDistanceBands();

    [Theory]
    [InlineData(null, MovementDistanceBand.Near)]
    [InlineData(10f, MovementDistanceBand.Near)]
    [InlineData(NearDistance, MovementDistanceBand.Mid)]
    [InlineData(50f, MovementDistanceBand.Mid)]
    [InlineData(FarDistance, MovementDistanceBand.Far)]
    [InlineData(200f, MovementDistanceBand.Far)]
    public void StationaryAgents_BandByDistance(float? distance, MovementDistanceBand expected)
    {
        Assert.Equal(expected, bands.Classify(distance, 0f, 0f, MovementDistanceBand.Mid));
    }

    [Theory]
    [InlineData(MovementDistanceBand.Near, NearDistance + 2f, MovementDistanceBand.Near)]
    [InlineData(MovementDistanceBand.Near, NearDistance + Hysteresis + 1f, MovementDistanceBand.Mid)]
    [InlineData(MovementDistanceBand.Far, FarDistance - 2f, MovementDistanceBand.Far)]
    [InlineData(MovementDistanceBand.Far, FarDistance - Hysteresis - 1f, MovementDistanceBand.Mid)]
    public void Hysteresis_KeepsPreviousBandUntilPastTheEdge(
        MovementDistanceBand previous,
        float distance,
        MovementDistanceBand expected)
    {
        Assert.Equal(expected, bands.Classify(distance, 0f, 0f, previous));
    }

    [Fact]
    public void ClosingCavalry_IsPromotedBeforeArriving()
    {
        // 90 m away is Far when still; a 20 m/s rider and a 10 m/s focus can be at 60 m within the lookahead.
        Assert.Equal(MovementDistanceBand.Far, bands.Classify(90f, 0f, 0f, MovementDistanceBand.Far));
        Assert.Equal(MovementDistanceBand.Mid, bands.Classify(90f, 20f, 10f, MovementDistanceBand.Far));
    }

    [Fact]
    public void FarHorses_AreHeldForLessTimeThanFarAgents()
    {
        float sinceLastSend = MountFarIntervalSeconds;
        Assert.True(bands.IsHeld(MovementDistanceBand.Far, carriesHorse: false, sinceLastSend));
        Assert.False(bands.IsHeld(MovementDistanceBand.Far, carriesHorse: true, sinceLastSend));
    }

    [Fact]
    public void Slack_ReleasesASendJustBeforeTheInterval()
    {
        // At 40 Hz bulk, the second tick after a send lands just under 1/20 s; the slack lets it through.
        Assert.False(bands.IsHeld(MovementDistanceBand.Mid, carriesHorse: false, secondsSinceLastSend: 0.049f));
        Assert.True(bands.IsHeld(MovementDistanceBand.Mid, carriesHorse: false, secondsSinceLastSend: 0.025f));
    }
}
