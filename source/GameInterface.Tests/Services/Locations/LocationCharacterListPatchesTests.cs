using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Patches;
using Moq;
using System;
using Xunit;
using MissionRemoval = GameInterface.Services.Locations.Patches.LocationCharacterListPatches.MissionRemoval;

namespace GameInterface.Tests.Services.Locations;

/// <summary>Covers how the location removal patch decides a client's removal of a synced NPC.</summary>
public class LocationCharacterListPatchesTests
{
    [Theory]
    // current, active, host, passage, contains
    [InlineData(true, true, true, true, true, MissionRemoval.RunOriginal)]
    [InlineData(false, true, true, false, true, MissionRemoval.RunOriginal)]
    [InlineData(true, false, false, false, true, MissionRemoval.RunOriginal)]
    [InlineData(true, true, true, false, true, MissionRemoval.Request)]
    [InlineData(true, true, false, false, true, MissionRemoval.BlockNonHost)]
    [InlineData(true, true, true, false, false, MissionRemoval.AlreadyGone)]
    public void DecideMissionRemoval_RequestsOnlyPresentNpcsOnTheHost(
        bool isCurrentLocation, bool missionActive, bool isHost, bool isPassageMove, bool containsEntry, Enum expected)
    {
        var authority = new Mock<ILocationNpcAuthorityState>();
        authority.Setup(state => state.GetMissionAuthority()).Returns((missionActive, isHost));

        Assert.Equal(expected, LocationCharacterListPatches.DecideMissionRemoval(
            authority.Object, isCurrentLocation: isCurrentLocation, isPassageMove: isPassageMove,
            containsEntry: containsEntry));
    }
}
