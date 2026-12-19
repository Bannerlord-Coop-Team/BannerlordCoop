using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Projects reserve slots and remembers committed assignments for later waves.</summary>
public interface IArmyReserves
{
    void Register(PartyReserve[] parties);
    void Replace(PartyReserve[] remaining);
    ArmyReserveSlots[] Split(ArmyFormation[] formations);
    void Commit(ArmyReserveSlots[] assignments);
    IEnumerable<(Agent Agent, int Slot)> PlaceLate(IEnumerable<CoopAgentInfo> late, IEnumerable<CoopAgentInfo> placed, ArmyFormation[] formations);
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

    public void Replace(PartyReserve[] remaining)
    {
        reserves.Clear();
        Register(remaining);
    }

    // Follow the leader's actual distribution of each troop type, including the effects of filters.
    // An unseen type follows its class, and an unseen class the slots the leader gave it. Only the supplier later
    // consumes these seeds.
    public ArmyReserveSlots[] Split(ArmyFormation[] formations)
    {
        return reserves.Count == 0 ? null : Project(reserves.Values, DeployedTroops(formations), formations);
    }

    private IEnumerable<(int Slot, string Character, int Class)> DeployedTroops(ArmyFormation[] formations)
    {
        foreach (var formation in formations)
        {
            if (formation.IsUnassigned) continue;
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
                if (registry.TryGetAgentInfo(id, out var info) && TryDescribe(info, formation.Slot, out var troop)) yield return troop;
        }
    }

    private bool TryDescribe(CoopAgentInfo info, int slot, out (int Slot, string Character, int Class) troop)
    {
        var character = casualties.GetOrDefault(info.AgentId).TroopCharacterId;
        troop = (slot, character, (int)info.Agent.Character.GetFormationClass());
        return character != null && !info.Agent.Character.IsHero;
    }

    // A withdrawn party returns with new agents, which no layout lists. They follow the same split as reserves.
    public IEnumerable<(Agent Agent, int Slot)> PlaceLate(IEnumerable<CoopAgentInfo> late, IEnumerable<CoopAgentInfo> placed,
        ArmyFormation[] formations)
    {
        var agents = late.Select(info => info.Agent).ToArray();
        var entries = late.Select((info, i) => new TroopReserveEntry(i, casualties.GetOrDefault(info.AgentId).TroopCharacterId ?? "",
            (int)info.Agent.Character.GetFormationClass())).ToArray();
        var deployed = new List<(int, string, int)>();
        foreach (var info in placed)
            if (info.Agent.Formation != null && TryDescribe(info, (int)info.Agent.Formation.FormationIndex, out var troop)) deployed.Add(troop);
        var slots = Project(new[] { new PartyReserve(null, 0, entries) }, deployed, formations)[0].Slots;
        return agents.Zip(slots, (agent, slot) => (agent, (int)slot));
    }

    internal static ArmyReserveSlots[] Project(IEnumerable<PartyReserve> parties,
        IEnumerable<(int Slot, string Character, int Class)> deployed, ArmyFormation[] formations)
    {
        var byType = new Dictionary<string, List<int>>();
        var byClass = new Dictionary<int, List<int>>();
        foreach (var (slot, character, troopClass) in deployed)
        {
            if (!byType.TryGetValue(character, out var type)) byType.Add(character, type = new());
            if (!byClass.TryGetValue(troopClass, out var group)) byClass.Add(troopClass, group = new());
            type.Add(slot);
            group.Add(slot);
        }

        // Every contributing party draws from the same rotations.
        var typeRotations = byType.ToDictionary(pair => pair.Key, pair => Interleave(pair.Value));
        var classRotations = byClass.ToDictionary(pair => pair.Key, pair => Interleave(pair.Value));
        var result = new List<ArmyReserveSlots>();
        foreach (var party in parties)
        {
            var slots = new byte[party.Entries.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var troop = party.Entries[i];
                if (!typeRotations.TryGetValue(troop.CharacterId, out var rotation)
                    && !classRotations.TryGetValue(troop.FormationClass, out rotation)
                    && !TryGetLayoutRotation((FormationClass)troop.FormationClass, out rotation))
                {
                    slots[i] = (byte)troop.FormationClass;
                    continue;
                }
                int slot = rotation.Dequeue();
                rotation.Enqueue(slot);
                slots[i] = (byte)slot;
            }
            result.Add(new ArmyReserveSlots(party.PartyId, party.Entries.Select(t => t.Seed).ToArray(), slots));
        }
        return result.ToArray();

        bool TryGetLayoutRotation(FormationClass troopClass, out Queue<int> rotation)
        {
            var split = formations.Where(formation => !formation.IsUnassigned && formation.Class.GetFormationClasses().Contains(troopClass))
                .SelectMany(formation => Enumerable.Repeat(formation.Slot, Math.Max(1, formation.Agents?.Length ?? 0))).ToList();
            rotation = Interleave(split);
            if (split.Count == 0) return false;
            classRotations.Add((int)troopClass, rotation);
            return true;
        }
    }

    // Space each slot's share through the whole wave, including waves smaller than the fielded army.
    private static Queue<int> Interleave(List<int> split)
    {
        var ranked = new List<(int Slot, double Rank)>();
        foreach (var group in split.GroupBy(slot => slot))
        {
            int count = group.Count();
            for (int i = 0; i < count; i++) ranked.Add((group.Key, (i + 0.5) / count));
        }
        return new Queue<int>(ranked.OrderBy(pair => pair.Rank).Select(pair => pair.Slot));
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
