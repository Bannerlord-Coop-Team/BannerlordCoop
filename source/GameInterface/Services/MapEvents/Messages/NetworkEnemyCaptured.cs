using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Sent by the server right before it ends a battle for "Capture the enemy.", so its winners wait for their loot.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkEnemyCaptured : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkEnemyCaptured(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
