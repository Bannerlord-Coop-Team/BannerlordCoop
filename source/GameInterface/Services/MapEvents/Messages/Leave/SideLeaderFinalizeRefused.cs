using Common.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] The server refused a side leader's request to finalize a battle another player hosts.
/// </summary>
public readonly struct SideLeaderFinalizeRefused : IEvent
{
    public readonly string MapEventId;
    /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp of its arrival at the server, or 0.</summary>
    public readonly long ArrivedTicks;

    public SideLeaderFinalizeRefused(string mapEventId, long arrivedTicks = 0)
    {
        MapEventId = mapEventId;
        ArrivedTicks = arrivedTicks;
    }
}
