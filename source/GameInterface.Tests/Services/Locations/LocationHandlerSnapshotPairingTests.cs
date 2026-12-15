using Common.Util;
using GameInterface.Services.Locations.Handlers;
using GameInterface.Services.Locations.Messages;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Xunit;

namespace GameInterface.Tests.Services.Locations;

/// <summary>Checks how a roster snapshot pairs with the synced entries a client already holds.</summary>
public class LocationHandlerSnapshotPairingTests
{
    [Fact]
    public void SameTemplateWithDifferentEntryIds_KeepsTheMatchingIdAndReplacesTheOther()
    {
        var stale = ObjectHelper.SkipConstructor<LocationCharacter>();
        var kept = ObjectHelper.SkipConstructor<LocationCharacter>();
        var newRow = Row("npc", "3");

        var (toRemove, toAdd) = LocationHandler.PairWithSnapshot(
            new[] { (stale, "npc", "1"), (kept, "npc", "2") },
            new[] { newRow, Row("npc", "2") });

        Assert.Same(stale, Assert.Single(toRemove));
        Assert.Same(newRow, Assert.Single(toAdd));
    }

    [Fact]
    public void HeroWithoutEntryId_MatchesItsRowAndStays()
    {
        var hero = ObjectHelper.SkipConstructor<LocationCharacter>();

        var (toRemove, toAdd) = LocationHandler.PairWithSnapshot(
            new[] { (hero, "hero", (string)null) },
            new[] { Row("hero", null) });

        Assert.Empty(toRemove);
        Assert.Empty(toAdd);
    }

    private static LocationCharacterData Row(string characterId, string entryId) =>
        new("tavern", characterId, null, null, "sp_notable", null, null, 0, false, true, entryId: entryId);
}
