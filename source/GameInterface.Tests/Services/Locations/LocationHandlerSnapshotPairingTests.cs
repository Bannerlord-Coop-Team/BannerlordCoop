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

        var (toRemove, toAdd, _) = LocationHandler.PairWithSnapshot(
            new[]
            {
                new LocationHandler.SyncedRosterEntry(stale, "npc", "1", unconfirmed: false),
                new LocationHandler.SyncedRosterEntry(kept, "npc", "2", unconfirmed: false),
            },
            new[] { newRow, Row("npc", "2") });

        Assert.Same(stale, Assert.Single(toRemove).Entry);
        Assert.Same(newRow, Assert.Single(toAdd));
    }

    [Fact]
    public void HeroesWithoutEntryIds_PairByCharacterId()
    {
        var staying = ObjectHelper.SkipConstructor<LocationCharacter>();
        var departing = ObjectHelper.SkipConstructor<LocationCharacter>();
        var arriving = Row("arriving-hero", null);

        var (toRemove, toAdd, _) = LocationHandler.PairWithSnapshot(
            new[]
            {
                new LocationHandler.SyncedRosterEntry(staying, "staying-hero", entryId: null, unconfirmed: false),
                new LocationHandler.SyncedRosterEntry(departing, "departing-hero", entryId: null, unconfirmed: false),
            },
            new[] { Row("staying-hero", null), arriving });

        Assert.Same(departing, Assert.Single(toRemove).Entry);
        Assert.Same(arriving, Assert.Single(toAdd));
    }

    [Fact]
    public void UnconfirmedEntries_AreConfirmedByAMatchingRow_AndKeptWithoutOne()
    {
        var matchedUnconfirmed = ObjectHelper.SkipConstructor<LocationCharacter>();
        var unmatchedUnconfirmed = ObjectHelper.SkipConstructor<LocationCharacter>();
        var unmatchedConfirmed = ObjectHelper.SkipConstructor<LocationCharacter>();

        var (toRemove, toAdd, toConfirm) = LocationHandler.PairWithSnapshot(
            new[]
            {
                new LocationHandler.SyncedRosterEntry(matchedUnconfirmed, "npc", "1", unconfirmed: true),
                new LocationHandler.SyncedRosterEntry(unmatchedUnconfirmed, "npc", "2", unconfirmed: true),
                new LocationHandler.SyncedRosterEntry(unmatchedConfirmed, "npc", "3", unconfirmed: false),
            },
            new[] { Row("npc", "1") });

        Assert.Same(unmatchedConfirmed, Assert.Single(toRemove).Entry);
        Assert.Same(matchedUnconfirmed, Assert.Single(toConfirm));
        Assert.Empty(toAdd);
    }

    [Fact]
    public void ConfirmedEntryMatchedByARow_IsConfirmedAgain()
    {
        var matchedConfirmed = ObjectHelper.SkipConstructor<LocationCharacter>();

        var (toRemove, toAdd, toConfirm) = LocationHandler.PairWithSnapshot(
            new[] { new LocationHandler.SyncedRosterEntry(matchedConfirmed, "npc", "1", unconfirmed: false) },
            new[] { Row("npc", "1") });

        // Confirming forgets an id that a local clear recorded, so a matched row must confirm a confirmed entry too.
        Assert.Same(matchedConfirmed, Assert.Single(toConfirm));
        Assert.Empty(toRemove);
        Assert.Empty(toAdd);
    }

    private static LocationCharacterData Row(string characterId, string? entryId) =>
        new("tavern", characterId, null, null, "sp_notable", null, null, 0, false, true, entryId: entryId);
}
