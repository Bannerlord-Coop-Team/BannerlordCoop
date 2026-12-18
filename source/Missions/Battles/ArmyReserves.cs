using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;

namespace Missions.Battles;

public enum ArmyRosterResult
{
    Valid,
    WaitingForGrant,
    DuplicateOrUnknownAgent,
    MissingSurvivor,
    DuplicateSeed,
    SupplyMismatch,
    UnlistedTroop,
    InactiveAgent,
}

/// <summary>Reconciles fielded identities with party supply and remembers slots for later waves.</summary>
public interface IArmyReserves
{
    void Register(PartyReserve[] parties);
    ArmyRosterResult PrepareInitial(string[] parties, IEnumerable<NetworkArmyRecoveryRoster> survivors, PartyReserve[] hostGrants,
        ArmyFormation[] formations);
    ArmyReserveSlots[] Split(ArmyFormation[] formations);
    void Commit(ArmyReserveSlots[] assignments);
    int GetSlot(CoopAgentOrigin origin);
}

/// <summary>Project the leader's deployed split onto the remaining supply without consuming it.</summary>
public class ArmyReserves : IArmyReserves
{
    private readonly INetworkAgentRegistry registry;
    private readonly ICasualtyAttributionMap casualties;
    private readonly Dictionary<string, PartyReserve> reserves = new();
    private readonly Dictionary<(string Party, int Seed), int> reserveSlots = new();

    public ArmyReserves(INetworkAgentRegistry registry, ICasualtyAttributionMap casualties)
    {
        this.registry = registry;
        this.casualties = casualties;
    }

    public void Register(PartyReserve[] parties)
    {
        foreach (var party in parties ?? Array.Empty<PartyReserve>())
        {
            if (party.Entries?.Length > 0) reserves[party.PartyId] = party;
            else reserves.Remove(party.PartyId);
        }
    }

    // Every surviving supplier must account for its fielded prefix. The departed supplier's last
    // progress can be ahead of or behind the mesh. ReinforcementFielder recovers precisely its missing seeds.
    public ArmyRosterResult PrepareInitial(string[] parties, IEnumerable<NetworkArmyRecoveryRoster> survivors, PartyReserve[] hostGrants,
        ArmyFormation[] formations)
    {
        var fielded = new HashSet<(string Party, int Seed)>();
        var agents = new HashSet<Guid>(survivors.SelectMany(r => r.Agents ?? Array.Empty<Guid>()));
        foreach (var formation in formations)
        {
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                if (!agents.Remove(id) || !registry.TryGetAgentInfo(id, out var info)
                    || info.Agent.Origin is not CoopAgentOrigin origin
                    || !fielded.Add((origin.MapEventPartyId, origin.UniqueSeed))) return ArmyRosterResult.DuplicateOrUnknownAgent;
            }
        }
        if (agents.Count != 0) return ArmyRosterResult.MissingSurvivor;

        var grants = (hostGrants ?? Array.Empty<PartyReserve>()).ToDictionary(p => p.PartyId);
        foreach (var roster in survivors)
            foreach (var party in roster.Reserves ?? Array.Empty<PartyReserve>())
                grants[party.PartyId] = party;

        var remaining = new List<PartyReserve>();
        var eligible = new HashSet<(string Party, int Seed)>();
        foreach (var id in parties)
        {
            if (!grants.TryGetValue(id, out var grant)) return ArmyRosterResult.WaitingForGrant;
            var entries = grant.Entries ?? Array.Empty<TroopReserveEntry>();
            var waiting = new List<TroopReserveEntry>();
            for (int i = 0; i < entries.Length; i++)
            {
                var key = (id, entries[i].Seed);
                if (!eligible.Add(key)) return ArmyRosterResult.DuplicateSeed;
                bool live = fielded.Remove(key);
                if (grant.IsReceiverPlayerParty && live != (i < grant.SuppliedCount)) return ArmyRosterResult.SupplyMismatch;
                if (!live) waiting.Add(entries[i]);
            }
            if (waiting.Count > 0) remaining.Add(new PartyReserve(id, 0, waiting.ToArray()));
        }
        if (fielded.Count != 0) return ArmyRosterResult.UnlistedTroop;
        reserves.Clear();
        Register(remaining.ToArray());
        return ArmyRosterResult.Valid;
    }

    // A returning leader can field a soldier the survivors counted in reserves. Match it exactly once.
    internal static ArmyRosterResult ValidateInitial(NetworkArmyDeployment layout, IEnumerable<CoopAgentInfo> fielded,
        bool leaderPresent)
    {
        var expected = new HashSet<Guid>();
        foreach (var formation in layout.Formations ?? Array.Empty<ArmyFormation>())
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
                if (!expected.Add(id)) return ArmyRosterResult.DuplicateOrUnknownAgent;

        var unfielded = new HashSet<(string Party, int Seed)>();
        if (leaderPresent)
            foreach (var party in layout.Reserves ?? Array.Empty<ArmyReserveSlots>())
                foreach (var seed in party.Seeds ?? Array.Empty<int>())
                    if (!unfielded.Add((party.PartyId, seed))) return ArmyRosterResult.DuplicateSeed;

        foreach (var info in fielded)
        {
            if (expected.Remove(info.AgentId)) continue;
            var origin = (CoopAgentOrigin)info.Agent.Origin;
            if (!unfielded.Remove((origin.MapEventPartyId, origin.UniqueSeed))) return ArmyRosterResult.UnlistedTroop;
        }
        return expected.Count == 0 ? ArmyRosterResult.Valid : ArmyRosterResult.InactiveAgent;
    }

    // Follow the leader's actual distribution of each troop type, including the effects of filters.
    // An unseen type follows its class. Only the supplier later consumes these seeds.
    public ArmyReserveSlots[] Split(ArmyFormation[] formations)
    {
        if (reserves.Count == 0) return null;
        var byType = new Dictionary<string, List<int>>();
        var byClass = new Dictionary<int, List<int>>();
        foreach (var formation in formations)
        {
            if (formation.Slot < 0) continue;
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                if (!registry.TryGetAgentInfo(id, out var info) || info.Agent.Character.IsHero) continue;
                var character = casualties.GetOrDefault(id).TroopCharacterId;
                if (character == null) continue;
                int troopClass = (int)info.Agent.Character.GetFormationClass();
                if (!byType.TryGetValue(character, out var type)) byType.Add(character, type = new());
                if (!byClass.TryGetValue(troopClass, out var group)) byClass.Add(troopClass, group = new());
                type.Add(formation.Slot);
                group.Add(formation.Slot);
            }
        }

        // Space each slot's share through the whole wave, including waves smaller than the fielded army.
        foreach (var split in byType.Values.Concat(byClass.Values)) Interleave(split);

        var result = new List<ArmyReserveSlots>();
        var next = new Dictionary<List<int>, int>();
        foreach (var party in reserves.Values)
        {
            var slots = new byte[party.Entries.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var troop = party.Entries[i];
                if (!byType.TryGetValue(troop.CharacterId, out var split) && !byClass.TryGetValue(troop.FormationClass, out split))
                {
                    slots[i] = (byte)troop.FormationClass;
                    continue;
                }
                next.TryGetValue(split, out int index);
                slots[i] = (byte)split[index % split.Count];
                next[split] = index + 1;
            }
            result.Add(new ArmyReserveSlots(party.PartyId, party.Entries.Select(t => t.Seed).ToArray(), slots));
        }
        return result.ToArray();
    }

    private static void Interleave(List<int> split)
    {
        var ranked = new List<(int Slot, double Rank)>();
        foreach (var group in split.GroupBy(slot => slot))
        {
            int count = group.Count();
            for (int i = 0; i < count; i++) ranked.Add((group.Key, (i + 0.5) / count));
        }
        split.Clear();
        foreach (var entry in ranked.OrderBy(pair => pair.Rank)) split.Add(entry.Slot);
    }

    public void Commit(ArmyReserveSlots[] assignments)
    {
        foreach (var party in assignments ?? Array.Empty<ArmyReserveSlots>())
            for (int i = 0; i < party.Slots.Length; i++)
                reserveSlots[(party.PartyId, party.Seeds[i])] = party.Slots[i];
        reserves.Clear();
    }

    public int GetSlot(CoopAgentOrigin origin) =>
        reserveSlots.TryGetValue((origin.MapEventPartyId, origin.UniqueSeed), out var planned)
            ? planned : (int)origin.Troop.GetFormationClass();
}
