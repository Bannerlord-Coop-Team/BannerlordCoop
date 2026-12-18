using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;

namespace Missions.Battles;

public interface IArmyReserves
{
    void Register(PartyReserve[] parties);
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
        foreach (var party in parties ?? Array.Empty<PartyReserve>()) reserves[party.PartyId] = party;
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
        foreach (var split in byType.Values.Concat(byClass.Values))
        {
            var order = split.GroupBy(slot => slot).SelectMany(group =>
                Enumerable.Range(0, group.Count()).Select(i => (Slot: group.Key, Rank: (i + 0.5) / group.Count())))
                .OrderBy(pair => pair.Rank).Select(pair => pair.Slot).ToArray();
            split.Clear();
            split.AddRange(order);
        }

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
