using System;
using System.Collections.Concurrent;

namespace Missions.Battles;

/// <summary>
/// The server matches a casualty by party and spawn seed, falling back to the character id
/// if a roster rebuild replaced the seed. Puppet origins also use the seed on replay.
/// </summary>
public readonly struct CasualtyAttribution
{
    public string MapEventPartyId { get; }
    public int TroopSeed { get; }
    public string TroopCharacterId { get; }

    public CasualtyAttribution(string mapEventPartyId, int troopSeed, string troopCharacterId)
    {
        MapEventPartyId = mapEventPartyId;
        TroopSeed = troopSeed;
        TroopCharacterId = troopCharacterId;
    }
}

/// <summary>
/// Per-agent casualty attribution captured at spawn and read on death, when the agent's owner reports the
/// casualty to the server. Written from the main thread (own-spawn capture) and the network thread (peer
/// puppet spawn), read on death — hence concurrent.
/// </summary>
public interface ICasualtyAttributionMap
{
    void Record(Guid agentId, string mapEventPartyId, int troopSeed, string troopCharacterId);

    /// <summary>The recorded attribution, or an empty default (null party/character ids) when none was captured.</summary>
    CasualtyAttribution GetOrDefault(Guid agentId);

    /// <summary>Remove the attribution and exclude this troop from recovery for the rest of the battle.</summary>
    void RecordRemoval(Guid agentId);

    /// <summary>Record a removal even when the troop died before its puppet registered.</summary>
    void RecordRemoval(string partyId, int troopSeed);

    /// <summary>Whether this reserve troop already left the field in this mission, including a rout.</summary>
    bool WasRemoved(string partyId, int troopSeed);
}

/// <inheritdoc cref="ICasualtyAttributionMap"/>
public class CasualtyAttributionMap : ICasualtyAttributionMap
{
    private readonly ConcurrentDictionary<Guid, CasualtyAttribution> attributions = new();
    private readonly ConcurrentDictionary<(string PartyId, int Seed), byte> removed = new();

    public void Record(Guid agentId, string mapEventPartyId, int troopSeed, string troopCharacterId)
        => attributions[agentId] = new CasualtyAttribution(mapEventPartyId, troopSeed, troopCharacterId);

    public CasualtyAttribution GetOrDefault(Guid agentId)
        => attributions.TryGetValue(agentId, out var attribution) ? attribution : default;

    public void RecordRemoval(Guid agentId)
    {
        if (attributions.TryRemove(agentId, out var troop))
            RecordRemoval(troop.MapEventPartyId, troop.TroopSeed);
    }

    public void RecordRemoval(string partyId, int troopSeed)
    {
        // Routs never change the campaign roster. Keep the original reserve seed after the agent is gone.
        if (partyId != null) removed.TryAdd((partyId, troopSeed), 0);
    }

    public bool WasRemoved(string partyId, int troopSeed) => removed.ContainsKey((partyId, troopSeed));
}
