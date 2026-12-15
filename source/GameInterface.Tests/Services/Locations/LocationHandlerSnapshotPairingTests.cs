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
    public void HeroesWithoutEntryIds_PairByCharacterId()
    {
        var staying = ObjectHelper.SkipConstructor<LocationCharacter>();
        var departing = ObjectHelper.SkipConstructor<LocationCharacter>();
        var arriving = Row("arriving-hero", null);

        var (toRemove, toAdd) = LocationHandler.PairWithSnapshot(
            new[] { (staying, "staying-hero", (string?)null), (departing, "departing-hero", null) },
            new[] { Row("staying-hero", null), arriving });

        Assert.Same(departing, Assert.Single(toRemove));
        Assert.Same(arriving, Assert.Single(toAdd));
    }

    private static LocationCharacterData Row(string characterId, string? entryId) =>
        new("tavern", characterId, null, null, "sp_notable", null, null, 0, false, true, entryId: entryId);
}
