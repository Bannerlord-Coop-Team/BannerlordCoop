using System;
using System.Collections.Generic;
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

    /// <summary>Whether this encounter started the pending join to the battle.</summary>
    bool IsWaitingForEncounter(PartyBase party, MapEvent mapEvent, PlayerEncounter encounter);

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
    /// <summary>Holds the original encounter until its request finishes.</summary>
    private sealed class JoinRequest
    {
        public JoinRequest(string requestId, MapEvent mapEvent, PlayerEncounter encounter)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
            Encounter = encounter;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
        public PlayerEncounter Encounter { get; }
        public bool AwaitingAttachment { get; set; }
    }

    private readonly Dictionary<PartyBase, JoinRequest> requests = new();
    // Game-thread callbacks own the joins, but session disposal can clear them.
    private readonly object sync = new();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter = null)
    {
        lock (sync)
        {
            if (requests.ContainsKey(party)) return false;
            requests.Add(party, new JoinRequest(requestId, mapEvent, encounter));
            return true;
        }
    }

    public bool IsWaiting(PartyBase party)
    {
        lock (sync) return requests.ContainsKey(party);
    }

    public bool IsWaitingFor(PartyBase party, MapEvent mapEvent)
    {
        lock (sync)
            return requests.TryGetValue(party, out var request) && ReferenceEquals(request.MapEvent, mapEvent);
    }

    public bool IsWaitingForEncounter(PartyBase party, MapEvent mapEvent, PlayerEncounter encounter)
    {
        lock (sync)
        {
            if (!requests.TryGetValue(party, out var request)) return false;
            return ReferenceEquals(request.MapEvent, mapEvent) && ReferenceEquals(request.Encounter, encounter);
        }
    }

    public bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent,
        out PlayerEncounter encounter, bool awaitingAttachment = false)
    {
        lock (sync)
        {
            foreach (var entry in requests)
            {
                var request = entry.Value;
                if (!string.Equals(request.RequestId, requestId, StringComparison.Ordinal)) continue;

                party = entry.Key;
                mapEvent = request.MapEvent;
                encounter = request.Encounter;
                if (awaitingAttachment && !ReferenceEquals(party.MapEvent, mapEvent))
                    request.AwaitingAttachment = true;
                else
                    requests.Remove(party);

                return true;
            }
        }

        party = null;
        mapEvent = null;
        encounter = null;
        return false;
    }

    public void ConfirmAttachment(PartyBase party, MapEvent mapEvent)
    {
        lock (sync)
        {
            if (!requests.TryGetValue(party, out var request) || !request.AwaitingAttachment) return;
            if (ReferenceEquals(request.MapEvent, mapEvent))
                requests.Remove(party);
        }
    }

    public void Clear()
    {
        lock (sync) requests.Clear();
    }
}
