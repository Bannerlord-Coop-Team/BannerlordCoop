using Common.Messaging;
using ProtoBuf;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Villages.Messages;

/// <summary>Published on the client when Continue is clicked on an undefended village force action.</summary>
public readonly struct ForceActionConclusionAttempted : IEvent
{
    public readonly MapEvent MapEvent;

    public ForceActionConclusionAttempted(MapEvent mapEvent)
    {
        MapEvent = mapEvent;
    }
}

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
