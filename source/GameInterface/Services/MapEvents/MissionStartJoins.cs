using LiteNetLib;
using System;
using System.Collections.Generic;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] The joins one mission start reserves. A player who is told to open the mission keeps theirs until they
/// answer or enter, and <see cref="CancelUntold"/> takes back the rest.</summary>
internal class MissionStartJoins
{
    private readonly IBattleJoinReservations joinReservations;
    private readonly string mapEventId;
    private readonly Dictionary<string, Guid> untold = new();

    public MissionStartJoins(IBattleJoinReservations joinReservations, string mapEventId)
    {
        this.joinReservations = joinReservations;
        this.mapEventId = mapEventId;
    }

    /// <summary>Reserves a join for the player, unless this start already did.</summary>
    public void Reserve(string controllerId, NetPeer peer)
    {
        if (!untold.ContainsKey(controllerId))
            untold.Add(controllerId, joinReservations.Reserve(mapEventId, controllerId, peer, entersMission: true));
    }

    /// <summary>Tells the player to open the mission. A send that fails leaves the join to <see cref="CancelUntold"/>.</summary>
    public void Tell(string controllerId, Action<Guid> send)
    {
        send(untold[controllerId]);
        untold.Remove(controllerId);
    }

    public void CancelUntold()
    {
        foreach (var join in untold)
            joinReservations.Cancel(mapEventId, join.Key, join.Value);
        untold.Clear();
    }
}
