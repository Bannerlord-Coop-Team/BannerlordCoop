using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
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

    /// <summary>Ends a waiting request by stored request id without needing a party lookup; false for an unknown id.</summary>
    bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent, out PlayerEncounter encounter,
        bool mayAttach = false);

    /// <summary>Consumes a late attachment only for the rejected request that created this membership.</summary>
    bool TryConsumeRejectedJoin(string requestId, PartyBase party, MapEvent mapEvent, out PlayerEncounter encounter);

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
        public JoinRequest(string requestId, MapEvent mapEvent, PlayerEncounter encounter)
        {
            RequestId = requestId;
            MapEvent = mapEvent;
            Encounter = encounter;
        }

        public string RequestId { get; }
        public MapEvent MapEvent { get; }
        public PlayerEncounter Encounter { get; }
    }

    private readonly ConcurrentDictionary<PartyBase, JoinRequest> requests =
        new ConcurrentDictionary<PartyBase, JoinRequest>();

    // Dropped battles must not retain old encounters if an admitted attachment never arrived.
    private ConditionalWeakTable<MapEvent, ConcurrentDictionary<string, (PartyBase Party, PlayerEncounter Encounter)>>
        rejectedJoins = new ConditionalWeakTable<MapEvent, ConcurrentDictionary<string, (PartyBase, PlayerEncounter)>>();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter = null) =>
        requests.TryAdd(party, new JoinRequest(requestId, mapEvent, encounter));

    public bool IsWaiting(PartyBase party) => requests.ContainsKey(party);

    public bool IsWaitingFor(PartyBase party, MapEvent mapEvent) =>
        requests.TryGetValue(party, out var request) &&
        ReferenceEquals(request.MapEvent, mapEvent);

    public bool TryComplete(string requestId, out PartyBase party, out MapEvent mapEvent,
        out PlayerEncounter encounter, bool mayAttach = false)
    {
        foreach (var entry in requests)
        {
            if (string.Equals(entry.Value.RequestId, requestId, StringComparison.Ordinal) &&
                requests.TryRemove(entry.Key, out var removed))
            {
                party = entry.Key;
                mapEvent = removed.MapEvent;
                encounter = removed.Encounter;
                if (mayAttach && encounter != null && !ReferenceEquals(party.MapEvent, mapEvent))
                    rejectedJoins.GetOrCreateValue(mapEvent)[requestId] = (party, encounter);
                return true;
            }
        }

        party = null;
        mapEvent = null;
        encounter = null;
        return false;
    }

    public bool TryConsumeRejectedJoin(string requestId, PartyBase party, MapEvent mapEvent, out PlayerEncounter encounter)
    {
        encounter = null;
        if (requestId == null || !rejectedJoins.TryGetValue(mapEvent, out var rejected) ||
            !rejected.TryGetValue(requestId, out var original) || !ReferenceEquals(original.Party, party) ||
            !rejected.TryRemove(requestId, out var consumed))
            return false;

        encounter = consumed.Encounter;
        return true;
    }

    public void Clear()
    {
        requests.Clear();
        rejectedJoins = new ConditionalWeakTable<MapEvent, ConcurrentDictionary<string, (PartyBase, PlayerEncounter)>>();
    }
}
