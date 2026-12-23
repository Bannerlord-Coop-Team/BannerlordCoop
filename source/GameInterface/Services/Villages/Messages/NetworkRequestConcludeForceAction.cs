using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Villages.Messages;

/// <summary>Sent by an attacker client to ask the server to conclude an undefended village force action.</summary>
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
