using Common.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] A side leader's finalize of a battle another player still hosts was refused. Its client does not
/// ask again, so the battle finalizes once its mission empties without a result.
/// </summary>
public readonly struct MapEventFinalizeRefused : IEvent
{
    public readonly string MapEventId;

    public MapEventFinalizeRefused(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
