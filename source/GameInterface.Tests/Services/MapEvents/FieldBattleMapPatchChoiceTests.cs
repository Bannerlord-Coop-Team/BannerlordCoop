using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Which map patch the server picks a field battle scene from when its own lookup comes back empty.</summary>
public class FieldBattleMapPatchChoiceTests
{
    private static readonly MapPatchData RequesterPatch = new() { sceneIndex = 5, normalizedCoordinates = new Vec2(0.4f, 0.6f) };

    [Fact]
    public void ChooseMapPatch_DefaultServerPatch_UsesRequesterPatch()
    {
        Assert.Equal(RequesterPatch, FieldBattleMissionInitializer.ChooseMapPatch(default, RequesterPatch));
    }

    [Fact]
    public void ChooseMapPatch_ServerPatch_KeepsServerPatch()
    {
        var serverPatch = new MapPatchData { sceneIndex = 0, normalizedCoordinates = new Vec2(0.5f, 0.5f) };

        Assert.Equal(serverPatch, FieldBattleMissionInitializer.ChooseMapPatch(serverPatch, RequesterPatch));
    }

    [Fact]
    public void ChooseMapPatch_DefaultServerPatchWithoutRequesterPatch_KeepsDefault()
    {
        Assert.Equal(default(MapPatchData), FieldBattleMissionInitializer.ChooseMapPatch(default, null));
    }
}
