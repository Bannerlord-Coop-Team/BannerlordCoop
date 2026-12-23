using Common.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] The server refused a side leader's request to finalize a battle another player hosts, or skipped the
/// finalize of a side whose leader left it empty while players are still in the mission.
/// </summary>
public readonly struct SideLeaderFinalizeRefused : IEvent
{
    public readonly string MapEventId;
    /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp of its arrival at the server, or of the skip.</summary>
    public readonly long ArrivedAt;

    public SideLeaderFinalizeRefused(string mapEventId, long arrivedAt)
    {
        MapEventId = mapEventId;
        ArrivedAt = arrivedAt;
    }
}
