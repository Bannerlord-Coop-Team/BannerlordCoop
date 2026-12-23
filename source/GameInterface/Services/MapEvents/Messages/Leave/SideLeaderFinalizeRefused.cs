using Coop.Api.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server, local] The server refused a side leader's request to finalize a battle whose mission is still occupied,
/// or that another player hosts. Also published when the last party leaves a side while players are in its mission,
/// so the battle still ends if the mission empties without a result.
/// </summary>
public readonly struct SideLeaderFinalizeRefused : IEvent
{
    public readonly string MapEventId;
    /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp of the request's arrival at the server, or of the last party leaving.</summary>
    public readonly long ArrivedAt;

    public SideLeaderFinalizeRefused(string mapEventId, long arrivedAt)
    {
        MapEventId = mapEventId;
        ArrivedAt = arrivedAt;
    }
}
