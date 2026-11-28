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
    /// <summary>Records a join request to the map event; false while the party already has a waiting join.</summary>
    bool TryStart(PartyBase party, MapEvent mapEvent, string requestId);

    /// <summary>Returns the party's waiting join request's map event and request id; false if none is waiting.</summary>
    bool TryGetWaiting(PartyBase party, out MapEvent mapEvent, out string requestId);

    /// <summary>Whether the party has a waiting join, which makes <see cref="TryStart"/> refuse a new one.</summary>
    bool HasRequest(PartyBase party);

    /// <summary>Ends a waiting request answered by a reply; false for an unknown or older request.</summary>
    bool TryComplete(PartyBase party, string requestId);

    /// <summary>Drops every request.</summary>
    void Clear();
}

/// <summary>
/// Holds each waiting join request by party and map event.
/// </summary>
internal sealed class BattleJoinRequestTracker : IBattleJoinRequestTracker
{
    private readonly struct JoinRequest
    {
        public JoinRequest(string requestId, MapEvent mapEvent)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
    }

    private readonly ConcurrentDictionary<PartyBase, JoinRequest> requests =
        new ConcurrentDictionary<PartyBase, JoinRequest>();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId) =>
        party != null && requests.TryAdd(party, new JoinRequest(requestId, mapEvent));

    public bool TryGetWaiting(PartyBase party, out MapEvent mapEvent, out string requestId)
    {
        if (party != null && requests.TryGetValue(party, out var request))
        {
            mapEvent = request.MapEvent;
            requestId = request.RequestId;
            return true;
        }

        mapEvent = null;
        requestId = null;
        return false;
    }

    public bool HasRequest(PartyBase party) => party != null && requests.ContainsKey(party);

    public bool TryComplete(PartyBase party, string requestId)
    {
        if (party == null || !requests.TryGetValue(party, out var request)) return false;
        if (!string.Equals(request.RequestId, requestId, StringComparison.Ordinal)) return false;

        return requests.TryRemove(party, out _);
    }

    public void Clear() => requests.Clear();
}
