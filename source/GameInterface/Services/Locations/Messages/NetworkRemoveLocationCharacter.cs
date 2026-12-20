using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Locations.Messages;

/// <summary>
/// Command to remove a character from a location's character list.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRemoveLocationCharacter : ICommand
{
    [ProtoMember(1)]
    public readonly string LocationId;
    [ProtoMember(2)]
    public readonly string CharacterId;
    // Set for an exact removal; CharacterId is then null.
    [ProtoMember(3)]
    public readonly string EntryId;
    // When true, the mission host's agent is already gone, so no receiver runs the mission notify. A peer's puppet is left
    // to the host's despawn message, not to this removal.
    [ProtoMember(4)]
    public readonly bool AgentAlreadyRemoved;

    public NetworkRemoveLocationCharacter(string locationId, string characterId, string entryId,
        bool agentAlreadyRemoved)
    {
        LocationId = locationId;
        CharacterId = characterId;
        EntryId = entryId;
        AgentAlreadyRemoved = agentAlreadyRemoved;
    }
}
