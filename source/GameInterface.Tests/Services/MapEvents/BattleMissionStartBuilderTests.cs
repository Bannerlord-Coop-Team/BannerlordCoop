using GameInterface.Services.MapEvents;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Players who enter a battle's mission later load the same scene as the first one.</summary>
public class BattleMissionStartBuilderTests
{
    [Fact]
    public void GetOrCreateMissionInitializerSnapshot_ReusesFirstBattleInitializer()
    {
        var builder = new BattleMissionStartBuilder(null!, null!);

        var initial = new MissionInitializerRecord("battle_terrain_026")
        {
            RandomTerrainSeed = 1234,
        };
        var later = new MissionInitializerRecord("battle_terrain_030")
        {
            RandomTerrainSeed = 5678,
        };

        var first = builder.GetOrCreateMissionInitializerSnapshot("map-event-1", () => initial);
        var repeated = builder.GetOrCreateMissionInitializerSnapshot("map-event-1", () => later);
        var otherBattle = builder.GetOrCreateMissionInitializerSnapshot("map-event-2", () => later);

        Assert.Equal("battle_terrain_026", first.SceneName);
        Assert.Equal(first.SceneName, repeated.SceneName);
        Assert.Equal(1234, repeated.RandomTerrainSeed);
        Assert.Equal("battle_terrain_030", otherBattle.SceneName);
    }
}
