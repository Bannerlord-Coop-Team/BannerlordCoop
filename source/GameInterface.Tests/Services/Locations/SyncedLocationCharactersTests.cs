using Common.Util;
using GameInterface.Services.Locations;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Xunit;

namespace GameInterface.Tests.Services.Locations;

/// <summary>Checks the unconfirmed flag that rebuilt puppet entries carry until the server matches them.</summary>
public class SyncedLocationCharactersTests
{
    [Fact]
    public void UnregisteredEntry_IsNoLongerUnconfirmed()
    {
        var entry = ObjectHelper.SkipConstructor<LocationCharacter>();
        SyncedLocationCharacters.RegisterUnconfirmed(entry, "7");
        // A second rebuild of the same entry must not throw.
        SyncedLocationCharacters.RegisterUnconfirmed(entry, "7");

        SyncedLocationCharacters.Unregister(entry);

        Assert.False(SyncedLocationCharacters.IsUnconfirmed(entry));
    }
}
