using GameInterface.Services.MapEvents.Extensions;
using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Tracks this client's battle joins until the server replies, one per party.</summary>
public interface IBattleJoinRequestTracker : IGameAbstraction
{
    /// <summary>Records a join request if the party has no pending join.</summary>
    bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter);

    /// <summary>Gets the party's pending join, if it has one.</summary>
    bool TryGetPendingJoin(PartyBase party, out PendingBattleJoin request);

    /// <summary>Checks whether the party is waiting to join the battle in this encounter.</summary>
    bool IsPendingForBattleOf(PartyBase party, PlayerEncounter encounter);

    /// <summary>Removes the matching request and returns the original battle and encounter.</summary>
    bool TryComplete(string requestId, out PendingBattleJoin request);

    /// <summary>Drops every request.</summary>
    void Clear();
}

/// <summary>Holds the original party, battle and encounter until the join finishes.</summary>
public readonly struct PendingBattleJoin
{
    internal PendingBattleJoin(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter)
    {
        Party = party;
        MapEvent = mapEvent;
        RequestId = requestId;
        Encounter = encounter;
    }

    internal PartyBase Party { get; }
    internal MapEvent MapEvent { get; }
    internal PlayerEncounter Encounter { get; }
    internal string RequestId { get; }

    internal bool IsInOriginalEncounter(PlayerEncounter encounter) =>
        ReferenceEquals(Encounter, encounter) && ReferenceEquals(MapEvent, encounter?._mapEvent);

    /// <summary>Checks that the main party's join is still open in its encounter and the party never reached the battle.</summary>
    internal bool IsUnattachedIn(PlayerEncounter encounter, PartyBase mainParty) =>
        ReferenceEquals(Party, mainParty) && IsInOriginalEncounter(encounter) && encounter.IsJoinedBattle && HasNotAttached;

    // Unlike IsInOriginalEncounter, any encounter on the battle matches, so a menu rebuilt for the same battle still sees the join.
    // Prefer encounter._mapEvent because the encountered party can leave the battle while the join is pending.
    internal bool IsForBattleOf(PlayerEncounter encounter) =>
        ReferenceEquals(MapEvent, encounter._mapEvent ?? encounter.GetEncounteredBattleOrNull());

    private bool HasNotAttached =>
        !ReferenceEquals(Party.MapEvent, MapEvent) && MapEvent.FindMapEventParty(Party) == null;
}

/// <summary>Holds pending joins by party. All changes except session clear run on the game thread.</summary>
internal sealed class BattleJoinRequestTracker : IBattleJoinRequestTracker
{
    private readonly ConcurrentDictionary<PartyBase, PendingBattleJoin> requests = new();

    public bool TryStart(PartyBase party, MapEvent mapEvent, string requestId, PlayerEncounter encounter)
    {
        return requests.TryAdd(party, new PendingBattleJoin(party, mapEvent, requestId, encounter));
    }

    public bool TryGetPendingJoin(PartyBase party, out PendingBattleJoin request)
    {
        request = default;
        return party != null && requests.TryGetValue(party, out request);
    }

    public bool IsPendingForBattleOf(PartyBase party, PlayerEncounter encounter) =>
        encounter != null && TryGetPendingJoin(party, out var request) && request.IsForBattleOf(encounter);

    public bool TryComplete(string requestId, out PendingBattleJoin request)
    {
        foreach (var entry in requests)
        {
            if (string.Equals(entry.Value.RequestId, requestId, StringComparison.Ordinal))
                return requests.TryRemove(entry.Key, out request);
        }

        request = default;
        return false;
    }

    public void Clear() => requests.Clear();
}
