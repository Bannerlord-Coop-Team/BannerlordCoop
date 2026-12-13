using Common.Messaging;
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
    /// <summary>Only host-requested mission removals set this entry id.</summary>
    [ProtoMember(3)]
    public readonly string EntryId;

    public NetworkRemoveLocationCharacter(string locationId, string characterId, string entryId = null)
    {
        LocationId = locationId;
        CharacterId = characterId;
        EntryId = entryId;
    }
}
