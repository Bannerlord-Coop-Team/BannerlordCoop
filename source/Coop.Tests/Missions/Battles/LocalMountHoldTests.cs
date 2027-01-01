using Missions.Battles;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public class LocalMountHoldTests
{
    [Fact]
    public void HoldsOnlyWhileTheIdlePlayerStillRidesTheHeldHorse()
    {
        Assert.Null(LocalMountHold.ReleaseReason(missionLive: true, heroIsMain: true, playerControlled: true,
            onHeldHorse: true, hasDeviceMovementInput: false));
    }

    [Theory]
    [InlineData(false, true, true, true, false, "mission ended")]
    [InlineData(true, false, true, true, false, "hero replaced")]
    [InlineData(true, true, false, true, false, "hero not player controlled")]
    [InlineData(true, true, true, false, false, "hero left the horse")]
    [InlineData(true, true, true, true, true, "player input")]
    public void ReleasesOnMissionEndReplacementAiTakeoverDismountOrPlayerInput(bool missionLive, bool heroIsMain,
        bool playerControlled, bool onHeldHorse, bool hasDeviceMovementInput, string reason)
    {
        Assert.Equal(reason, LocalMountHold.ReleaseReason(missionLive, heroIsMain, playerControlled, onHeldHorse,
            hasDeviceMovementInput));
    }
}
