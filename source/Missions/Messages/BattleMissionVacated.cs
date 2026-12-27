using Coop.Api.Messaging;

namespace Missions.Messages;

/// <summary>
/// [Server, local, game thread] A battle's mission is empty and nobody the server sent into it is still loading, so its
/// mission claim ends.
/// </summary>
public readonly struct BattleMissionVacated : IEvent
{
    public readonly string MapEventId;

    public BattleMissionVacated(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
