using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations.Messages;

/// <summary>
/// Event for when a character is removed from a <see cref="Location"/>'s character list.
/// </summary>
public readonly struct LocationCharacterRemoved : IEvent
{
    public readonly Location Location;
    public readonly CharacterObject Character;
    // Picks this NPC among others of its template; null when the roster holds no id for the entry, such as a hero.
    public readonly string EntryId;
    // When true, the mission host's agent is already gone, so no receiver runs the mission notify. A peer's puppet is left
    // to the host's despawn message, not to this removal.
    public readonly bool AgentAlreadyRemoved;

    public LocationCharacterRemoved(Location location, CharacterObject character, string entryId,
        bool agentAlreadyRemoved)
    {
        Location = location;
        Character = character;
        EntryId = entryId;
        AgentAlreadyRemoved = agentAlreadyRemoved;
    }
}
