using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations.Messages;

/// <summary>The mission host asks to remove a synced NPC without changing its local roster.</summary>
internal readonly struct LocationCharacterRemovalRequested : IEvent
{
    public readonly Location Location;
    public readonly string EntryId;

    public LocationCharacterRemovalRequested(Location location, string entryId)
    {
        Location = location;
        EntryId = entryId;
    }
}
