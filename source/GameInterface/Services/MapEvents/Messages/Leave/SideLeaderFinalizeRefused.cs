using Common.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] The server refused a side leader's request to finalize a battle another player hosts.
/// </summary>
public readonly struct SideLeaderFinalizeRefused : IEvent
{
    public readonly string MapEventId;

    public SideLeaderFinalizeRefused(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
