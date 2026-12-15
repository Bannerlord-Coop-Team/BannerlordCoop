using Common.Messaging;
using Common.Util;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Handlers;
using GameInterface.Services.Locations.Messages;
using Moq;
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
            new[] { (stale, "npc", "1", false), (kept, "npc", "2", false) },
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

        var (toRemove, toAdd, _) = LocationHandler.PairWithSnapshot(
            new[] { (staying, "staying-hero", (string?)null, false), (departing, "departing-hero", null, false) },
            new[] { Row("staying-hero", null), arriving });

        Assert.Same(departing, Assert.Single(toRemove));
        Assert.Same(arriving, Assert.Single(toAdd));
    }

    [Fact]
    public void PendingEntries_AreConfirmedByAMatchingRow_AndKeptWithoutOne()
    {
        var matchedPending = ObjectHelper.SkipConstructor<LocationCharacter>();
        var unmatchedPending = ObjectHelper.SkipConstructor<LocationCharacter>();
        var unmatchedConfirmed = ObjectHelper.SkipConstructor<LocationCharacter>();

        var (toRemove, toAdd, toConfirm) = LocationHandler.PairWithSnapshot(
            new[]
            {
                (matchedPending, "npc", "1", true),
                (unmatchedPending, "npc", "2", true),
                (unmatchedConfirmed, "npc", "3", false),
            },
            new[] { Row("npc", "1") });

        Assert.Same(unmatchedConfirmed, Assert.Single(toRemove));
        Assert.Same(matchedPending, Assert.Single(toConfirm));
        Assert.Empty(toAdd);
    }

    [Fact]
    public void UnregisteredEntry_IsNoLongerPending()
    {
        var roster = new LocationNpcRoster(Mock.Of<IMessageBroker>());
        var entry = ObjectHelper.SkipConstructor<LocationCharacter>();
        roster.RegisterUnconfirmed(entry, "7");
        // A second rebuild of the same entry must not throw.
        roster.RegisterUnconfirmed(entry, "7");

        roster.Unregister(entry);

        Assert.False(roster.IsUnconfirmed(entry));
    }

    private static LocationCharacterData Row(string characterId, string? entryId) =>
        new("tavern", characterId, null, null, "sp_notable", null, null, 0, false, true, entryId: entryId);
}
