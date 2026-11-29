using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// Tracks this client's battle join requests that wait for the server's reply, one per party.
/// </summary>
public interface IBattleJoinRequestTracker : IGameAbstraction
{
    /// <summary>Records a join request to the map event; false while the party already has a waiting join.</summary>
    bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter = null);

    /// <summary>Whether the party is waiting for any battle join reply.</summary>
    bool IsWaiting(PartyBase party);

    /// <summary>Whether the party currently has a waiting join request for <paramref name="mapEvent"/>.</summary>
    bool IsWaitingFor(PartyBase party, MapEvent mapEvent);

    /// <summary>Applies a reply. A provisional acceptance waits for membership or a correction.</summary>
    bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent, out PlayerEncounter encounter,
        bool awaitingAttachment = false);

    /// <summary>Forgets a provisional acceptance after the party has attached to its battle.</summary>
    void ConfirmAttachment(PartyBase party, MapEvent mapEvent);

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
        public JoinRequest(string requestId, MapEvent mapEvent, PlayerEncounter encounter, bool awaitingAttachment = false)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
            Encounter = encounter;
            AwaitingAttachment = awaitingAttachment;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
        public PlayerEncounter Encounter { get; }
        public bool AwaitingAttachment { get; }
    }

    private readonly ConcurrentDictionary<PartyBase, JoinRequest> requests =
        new ConcurrentDictionary<PartyBase, JoinRequest>();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter = null) =>
        requests.TryAdd(party, new JoinRequest(requestId, mapEvent, encounter));

    public bool IsWaiting(PartyBase party) => requests.ContainsKey(party);

    public bool IsWaitingFor(PartyBase party, MapEvent mapEvent) =>
        requests.TryGetValue(party, out var request) &&
        ReferenceEquals(request.MapEvent, mapEvent);

    public bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent,
        out PlayerEncounter encounter, bool awaitingAttachment = false)
    {
        foreach (var entry in requests)
        {
            var request = entry.Value;
            if (!string.Equals(request.RequestId, requestId, StringComparison.Ordinal)) continue;

            bool attachmentPending = awaitingAttachment && !ReferenceEquals(entry.Key.MapEvent, request.MapEvent);
            bool updated = attachmentPending
                ? requests.TryUpdate(entry.Key, new JoinRequest(requestId, request.MapEvent, request.Encounter,
                    awaitingAttachment: true), request)
                : requests.TryRemove(entry.Key, out _);
            if (!updated) continue;

            party = entry.Key;
            mapEvent = request.MapEvent;
            encounter = request.Encounter;
            return true;
        }

        party = null;
        mapEvent = null;
        encounter = null;
        return false;
    }

    public void ConfirmAttachment(PartyBase party, MapEvent mapEvent)
    {
        if (requests.TryGetValue(party, out var request) &&
            request.AwaitingAttachment && ReferenceEquals(request.MapEvent, mapEvent))
            requests.TryRemove(party, out _);
    }

    public void Clear() => requests.Clear();
}
