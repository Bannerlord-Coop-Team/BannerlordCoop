using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Villages.Messages;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRequestConcludeForceAction : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkRequestConcludeForceAction(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
