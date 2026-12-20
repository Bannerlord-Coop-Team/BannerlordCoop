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
    // Picks this NPC among others of its template; null for heroes and NPCs never sent.
    public readonly string EntryId;
    // The mission host's agent is already gone and peers' puppets leave with its despawn message, so no receiver runs the mission notify.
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
