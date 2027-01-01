using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>The exterior deployment check, sent before a refused entrant leaves the mission.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkSiegeDeploymentResult : IEvent
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    [ProtoMember(2)]
    public readonly bool Accepted;

    public NetworkSiegeDeploymentResult(string mapEventId, bool accepted)
    {
        MapEventId = mapEventId;
        Accepted = accepted;
    }
}
