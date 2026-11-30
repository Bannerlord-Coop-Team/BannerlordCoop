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
    bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter);

    /// <summary>Whether the party is waiting for any battle join reply.</summary>
    bool IsWaiting(PartyBase party);

    /// <summary>Whether the party currently has a waiting join request for <paramref name="mapEvent"/>.</summary>
    bool IsWaitingFor(PartyBase party, MapEvent mapEvent);

    /// <summary>Whether this encounter started the pending join to the battle.</summary>
    bool IsWaitingForEncounter(PartyBase party, MapEvent mapEvent, PlayerEncounter encounter);

    /// <summary>Removes the request and returns its original battle and encounter.</summary>
    bool TryComplete(string requestId, out PendingBattleJoin request);

    /// <summary>Keeps a provisionally accepted request pending until membership arrives or the server corrects it.</summary>
    bool TryAcceptProvisionally(string requestId);

    /// <summary>Forgets a provisional acceptance after the party has attached to its battle.</summary>
    void ConfirmAttachment(PartyBase party, MapEvent mapEvent);

    /// <summary>Removes the party's pending request for the destroyed battle.</summary>
    bool TryCancelForBattle(PartyBase party, MapEvent mapEvent);

    /// <summary>Drops every request.</summary>
    void Clear();
}

/// <summary>Holds the original encounter and battle until the join finishes.</summary>
public sealed class PendingBattleJoin
{
    internal PendingBattleJoin(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter)
    {
        Party = party;
        MapEvent = mapEvent;
        RequestId = requestId;
        Encounter = encounter;
    }

    public PartyBase Party { get; }
    public MapEvent MapEvent { get; }
    public PlayerEncounter Encounter { get; }
    internal string RequestId { get; }
    internal bool AwaitingAttachment { get; set; }
}

/// <summary>Holds each waiting join request by party and map event.</summary>
internal sealed class BattleJoinRequestTracker : IBattleJoinRequestTracker
{
    private readonly Dictionary<PartyBase, PendingBattleJoin> requests = new();
    // Game-thread callbacks own the joins, but session disposal can clear them.
    private readonly object sync = new();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter)
    {
        lock (sync)
        {
            if (requests.ContainsKey(party)) return false;
            requests.Add(party, new PendingBattleJoin(party, mapEvent, requestId, encounter));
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

    public bool TryComplete(string requestId, out PendingBattleJoin request)
    {
        lock (sync)
        {
            request = FindRequest(requestId);
            if (request == null) return false;
            return requests.Remove(request.Party);
        }
    }

    public bool TryAcceptProvisionally(string requestId)
    {
        lock (sync)
        {
            var request = FindRequest(requestId);
            if (request == null) return false;

            if (ReferenceEquals(request.Party.MapEvent, request.MapEvent))
                return requests.Remove(request.Party);

            request.AwaitingAttachment = true;
            return true;
        }
    }

    private PendingBattleJoin FindRequest(string requestId)
    {
        foreach (var request in requests.Values)
            if (string.Equals(request.RequestId, requestId, StringComparison.Ordinal))
                return request;

        return null;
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

    public bool TryCancelForBattle(PartyBase party, MapEvent mapEvent)
    {
        lock (sync)
        {
            if (!requests.TryGetValue(party, out var request) || !ReferenceEquals(request.MapEvent, mapEvent))
                return false;

            return requests.Remove(party);
        }
    }

    public void Clear()
    {
        lock (sync) requests.Clear();
    }
}
