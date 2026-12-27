using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.MapEvents;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>When the open menu is the battle menu of the given battle.</summary>
public class EncounterMenuConditionRefresherTests
{
    [Theory]
    [InlineData(true, true, "encounter", true)]
    [InlineData(false, true, "encounter", false)]
    [InlineData(true, false, "encounter", false)]
    [InlineData(true, true, "join_encounter", false)]
    [InlineData(true, true, null, false)]
    public void IsBattleMenuOpen_OnlyForTheEncounteredBattlesMenuOnTheMap(bool isEncounteredBattle, bool isMapActive, string? menuId, bool expected)
    {
        var mapEvent = ObjectHelper.SkipConstructor<MapEvent>();
        var encounteredBattle = isEncounteredBattle ? mapEvent : ObjectHelper.SkipConstructor<MapEvent>();

        Assert.Equal(expected, EncounterMenuConditionRefresher.IsBattleMenuOpen(mapEvent, encounteredBattle, isMapActive, menuId));
    }
}
