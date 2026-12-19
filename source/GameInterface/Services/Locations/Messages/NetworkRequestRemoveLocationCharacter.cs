using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Locations.Messages;

/// <summary>The elected NPC host asks the server to remove one synced entry from its current mission.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRequestRemoveLocationCharacter : ICommand
{
    [ProtoMember(1)]
    public readonly string LocationId;
    [ProtoMember(2)]
    public readonly string EntryId;

    public NetworkRequestRemoveLocationCharacter(string locationId, string entryId)
    {
        LocationId = locationId;
        EntryId = entryId;
    }
}
