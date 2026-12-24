using Coop.Api.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] The server refused a side leader's request to finalize a battle whose mission is still occupied,
/// or that another player hosts, or skipped the finalize of a side its leader left empty with players in the mission.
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
