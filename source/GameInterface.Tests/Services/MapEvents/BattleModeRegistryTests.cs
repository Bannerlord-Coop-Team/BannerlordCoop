using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Tests map-event-scoped client battle mode tracking.</summary>
public class BattleModeRegistryTests
{
    [Fact]
    public void End_DifferentMapEvent_DoesNotClearCurrentMode()
    {
        var registry = new BattleModeRegistry();
        registry.Begin("current-map-event", BattleStartMode.Mission);

        Assert.False(registry.End("old-map-event"));
        Assert.True(registry.IsMission("current-map-event"));
    }

    [Fact]
    public void End_CurrentMapEvent_ClearsModeAndReportsChange()
    {
        var registry = new BattleModeRegistry();
        registry.Begin("current-map-event", BattleStartMode.Mission);

        Assert.True(registry.End("current-map-event"));
        Assert.False(registry.IsMission("current-map-event"));
    }

    // BR-104: the client's mode record is scoped to the battle instance id, so a query keyed by a previous or
    // unrelated battle's map-event id never observes the current mission's mode — a message from a different
    // battle cannot be mistaken for the current one.
    [Fact]
    [Trait("Requirement", "BR-104")]
    public void IsMission_ForForeignMapEventId_DoesNotSeeTheCurrentMission()
    {
        var registry = new BattleModeRegistry();
        registry.Begin("current-map-event", BattleStartMode.Mission);

        Assert.True(registry.IsMission("current-map-event"));
        Assert.False(registry.IsMission("previous-map-event"));
        Assert.False(registry.IsSimulation("previous-map-event"));
    }
}
