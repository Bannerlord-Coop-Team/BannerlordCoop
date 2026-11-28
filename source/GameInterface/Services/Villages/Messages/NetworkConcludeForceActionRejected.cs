using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Villages.Messages;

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
