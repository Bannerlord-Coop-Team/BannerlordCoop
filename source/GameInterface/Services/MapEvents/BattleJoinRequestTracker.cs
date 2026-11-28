using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// Tracks this client's battle join requests that wait for the server's reply, one per party.
/// </summary>
public interface IBattleJoinRequestTracker : IGameAbstraction
{
    /// <summary>Records a join request to the map event; false while the party already has a waiting or cancelled join.</summary>
    bool TryStart(PartyBase party, MapEvent mapEvent, string mapEventId, string requestId);

    /// <summary>Returns the party's waiting join request's map event and request id; false if none is waiting.</summary>
    bool TryGetWaiting(PartyBase party, out MapEvent mapEvent, out string requestId);

    /// <summary>Whether the party has a waiting or cancelled join, which makes <see cref="TryStart"/> refuse a new one.</summary>
    bool HasRequest(PartyBase party);

    /// <summary>Marks the party's waiting join to the map event cancelled and returns its map event id; false when no waiting join matches it.</summary>
    bool TryCancel(PartyBase party, MapEvent mapEvent, out string mapEventId);

    /// <summary>Whether the party's join to the map event was cancelled and not yet ended by <see cref="EndCancelled"/>.</summary>
    bool IsCancelled(PartyBase party, MapEvent mapEvent);

    /// <summary>Ends a waiting request answered by a reply; false for an unknown, older, or already cancelled request.</summary>
    bool TryComplete(PartyBase party, string requestId);

    /// <summary>Drops the party's cancelled join once the server's removal acknowledgement for that map event arrives.</summary>
    bool EndCancelled(PartyBase party, string mapEventId = null);

    /// <summary>Drops every request.</summary>
    void Clear();
}

/// <summary>
/// Holds each request by party, with its map event and whether the player cancelled it.
/// </summary>
internal sealed class BattleJoinRequestTracker : IBattleJoinRequestTracker
{
    private enum JoinState { Waiting, Cancelled }

    private readonly struct JoinRequest
    {
        public JoinRequest(string requestId, MapEvent mapEvent, string mapEventId, JoinState state)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
            MapEventId = mapEventId;
            State = state;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
        public string MapEventId { get; }
        public JoinState State { get; }
    }

    private readonly ConcurrentDictionary<PartyBase, JoinRequest> requests =
        new ConcurrentDictionary<PartyBase, JoinRequest>();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string mapEventId, string requestId) =>
        requests.TryAdd(party, new JoinRequest(requestId, mapEvent, mapEventId, JoinState.Waiting));

    public bool TryGetWaiting(PartyBase party, out MapEvent mapEvent, out string requestId)
    {
        if (party != null && requests.TryGetValue(party, out var request) && request.State == JoinState.Waiting)
        {
            mapEvent = request.MapEvent;
            requestId = request.RequestId;
            return true;
        }

        mapEvent = null;
        requestId = null;
        return false;
    }

    public bool HasRequest(PartyBase party) => requests.ContainsKey(party);

    public bool TryCancel(PartyBase party, MapEvent mapEvent, out string mapEventId)
    {
        if (!requests.TryGetValue(party, out var request) ||
            request.MapEvent != mapEvent ||
            request.State != JoinState.Waiting)
        {
            mapEventId = null;
            return false;
        }

        requests[party] = new JoinRequest(request.RequestId, mapEvent, request.MapEventId, JoinState.Cancelled);
        mapEventId = request.MapEventId;
        return true;
    }

    public bool IsCancelled(PartyBase party, MapEvent mapEvent) =>
        requests.TryGetValue(party, out var request) && request.MapEvent == mapEvent && request.State == JoinState.Cancelled;

    public bool TryComplete(PartyBase party, string requestId)
    {
        if (!requests.TryGetValue(party, out var request)) return false;
        if (!string.Equals(request.RequestId, requestId, StringComparison.Ordinal)) return false;
        if (request.State != JoinState.Waiting) return false;

        return requests.TryRemove(party, out _);
    }

    public bool EndCancelled(PartyBase party, string mapEventId = null)
    {
        if (!requests.TryGetValue(party, out var request)) return false;
        if (request.State != JoinState.Cancelled) return false;
        if (!string.IsNullOrEmpty(mapEventId) && !string.Equals(request.MapEventId, mapEventId, StringComparison.Ordinal))
            return false;

        return requests.TryRemove(party, out _);
    }

    public void Clear() => requests.Clear();
}
