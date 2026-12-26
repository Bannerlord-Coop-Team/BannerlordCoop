using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations.Messages;

/// <summary>
/// Event for when a <see cref="Location"/>'s character list is cleared.
/// </summary>
public readonly struct AllLocationCharactersRemoved : IEvent
{
    public readonly Location Location;
    // Entry ids of the synced NPCs the list held before the clear.
    public readonly string[] EntryIds;

    public AllLocationCharactersRemoved(Location location, string[] entryIds)
    {
        Location = location;
        EntryIds = entryIds;
    }
}
