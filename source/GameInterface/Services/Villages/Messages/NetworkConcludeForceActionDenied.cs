using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Villages.Messages;

/// <summary>Sent by the server when an undefended force-action conclusion is denied because defenders or a live battle exist.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkConcludeForceActionDenied : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkConcludeForceActionDenied(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
