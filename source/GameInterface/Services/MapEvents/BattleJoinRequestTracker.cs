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
    bool TryStart(PartyBase party, MapEvent mapEvent, string requestId);

    /// <summary>Whether the party has a waiting or cancelled join, which makes <see cref="TryStart"/> refuse a new one.</summary>
    bool HasRequest(PartyBase party);

    /// <summary>Marks the party's waiting join to the map event cancelled; false when no waiting join matches it.</summary>
    bool TryCancel(PartyBase party, MapEvent mapEvent);

    /// <summary>Whether the party's join to the map event was cancelled and not yet ended by <see cref="EndCancelled"/>.</summary>
    bool IsCancelled(PartyBase party, MapEvent mapEvent);

    /// <summary>Ends a waiting request answered by a reply; false for an unknown, older, or already cancelled request.</summary>
    bool TryComplete(PartyBase party, string requestId);

    /// <summary>Drops the party's cancelled join once the server's removal broadcast arrives.</summary>
    void EndCancelled(PartyBase party);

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
        public JoinRequest(string requestId, MapEvent mapEvent, JoinState state)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
            State = state;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
        public JoinState State { get; }
    }

    private readonly ConcurrentDictionary<PartyBase, JoinRequest> requests =
        new ConcurrentDictionary<PartyBase, JoinRequest>();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId) =>
        requests.TryAdd(party, new JoinRequest(requestId, mapEvent, JoinState.Waiting));

    public bool HasRequest(PartyBase party) => requests.ContainsKey(party);

    public bool TryCancel(PartyBase party, MapEvent mapEvent)
    {
        if (!requests.TryGetValue(party, out var request)) return false;
        if (request.MapEvent != mapEvent || request.State != JoinState.Waiting) return false;

        requests[party] = new JoinRequest(request.RequestId, mapEvent, JoinState.Cancelled);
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

    public void EndCancelled(PartyBase party)
    {
        if (!requests.TryGetValue(party, out var request)) return;
        if (request.State != JoinState.Cancelled) return;

        requests.TryRemove(party, out _);
    }

    public void Clear() => requests.Clear();
}
