using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Villages.Messages;

/// <summary>Sent by the server when an undefended force-action conclusion is rejected because defenders or a live battle exist.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkConcludeForceActionRejected : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkConcludeForceActionRejected(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
