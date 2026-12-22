using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Locations.Messages;

/// <summary>
/// Command to clear a location's character list.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRemoveAllLocationCharacters : ICommand
{
    [ProtoMember(1)]
    public readonly string LocationId;
    // The server's cleared entry ids, so a receiver missing one of them still records its removal.
    [ProtoMember(2)]
    public readonly string[] EntryIds;

    public NetworkRemoveAllLocationCharacters(string locationId, string[] entryIds)
    {
        LocationId = locationId;
        EntryIds = entryIds;
    }
}
