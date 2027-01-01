using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Sent by a client to ask the server to end its battle as a win over an enemy that can no longer fight.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkRequestCaptureEnemy : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkRequestCaptureEnemy(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
