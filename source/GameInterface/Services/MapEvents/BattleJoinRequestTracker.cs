using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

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

    /// <summary>Whether the party currently has a waiting join request for <paramref name="mapEvent"/>.</summary>
    bool IsWaitingFor(PartyBase party, MapEvent mapEvent);

    /// <summary>Ends a waiting request by stored request id without needing a party lookup; false for an unknown id.</summary>
    bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent);

    /// <summary>Drops every request.</summary>
    void Clear();
}

/// <summary>
/// Holds each waiting join request by party and map event, plus the shared pending encounter tooltip text.
/// </summary>
internal sealed class BattleJoinRequestTracker : IBattleJoinRequestTracker
{
    internal static readonly TextObject PendingTooltip = new("{=str_coop_battle_join_pending}Waiting for the server to finish your battle join.");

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

    public bool IsWaitingFor(PartyBase party, MapEvent mapEvent) =>
        party != null &&
        mapEvent != null &&
        requests.TryGetValue(party, out var request) &&
        ReferenceEquals(request.MapEvent, mapEvent);

    public bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent)
    {
        if (!string.IsNullOrEmpty(requestId))
        {
            foreach (var entry in requests)
            {
                if (string.Equals(entry.Value.RequestId, requestId, StringComparison.Ordinal) &&
                    requests.TryRemove(entry.Key, out var removed))
                {
                    party = entry.Key;
                    mapEvent = removed.MapEvent;
                    return true;
                }
            }
        }

        party = null;
        mapEvent = null;
        return false;
    }

    public void Clear() => requests.Clear();
}
