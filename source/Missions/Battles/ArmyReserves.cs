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
        troop = (slot, character, (int)info.RegisteredAgent.Character.GetFormationClass());
        return character != null && !info.RegisteredAgent.Character.IsHero;
    }

    // A withdrawn party returns with new agents, which no layout lists. They follow the same split as reserves.
    public IEnumerable<(Agent Agent, int Slot)> PlaceLate(IEnumerable<CoopAgentInfo> late, IEnumerable<CoopAgentInfo> placed,
        ArmyFormation[] formations)
    {
        var deployed = new List<(int, string, int)>();
        foreach (var info in placed)
            if (info.Agent.Formation != null && TryDescribe(info, (int)info.Agent.Formation.FormationIndex, out var troop)) deployed.Add(troop);
        var split = new TroopSplit(deployed, formations);
        foreach (var info in late)
            yield return (info.Agent, split.NextSlot(casualties.GetOrDefault(info.AgentId).TroopCharacterId, info.Agent.Character.GetFormationClass()));
    }

    internal static ArmyReserveSlots[] Project(IEnumerable<PartyReserve> parties,
        IEnumerable<(int Slot, string Character, int Class)> deployed, ArmyFormation[] formations)
    {
        // Every contributing party draws from the same rotations.
        var split = new TroopSplit(deployed, formations);
        return parties.Select(party => new ArmyReserveSlots(party.PartyId,
            party.Entries.Select(troop => troop.Seed).ToArray(),
            party.Entries.Select(troop => (byte)split.NextSlot(troop.CharacterId, (FormationClass)troop.FormationClass)).ToArray())).ToArray();
    }

    /// <summary>The one rule for where a soldier outside the layout goes: like its type, else its class, else a slot of that class.</summary>
    private sealed class TroopSplit
    {
        private readonly Dictionary<string, Queue<int>> byType;
        private readonly Dictionary<int, Queue<int>> byClass;
        private readonly ArmyFormation[] formations;

        public TroopSplit(IEnumerable<(int Slot, string Character, int Class)> deployed, ArmyFormation[] formations)
        {
            var troops = deployed.ToArray();
            byType = troops.GroupBy(troop => troop.Character).ToDictionary(type => type.Key, type => Interleave(type.Select(troop => troop.Slot)));
            byClass = troops.GroupBy(troop => troop.Class).ToDictionary(group => group.Key, group => Interleave(group.Select(troop => troop.Slot)));
            this.formations = formations;
        }

        // Each call moves on to the next slot in the rotation.
        public int NextSlot(string character, FormationClass troopClass)
        {
            if (character == null || !byType.TryGetValue(character, out var rotation))
            {
                // Keep the rotation, or every soldier of an unseen class would get its first slot.
                if (!byClass.TryGetValue((int)troopClass, out rotation)) byClass.Add((int)troopClass, rotation = SlotsFor(troopClass));
            }
            if (rotation.Count == 0) return (int)troopClass;
            int slot = rotation.Dequeue();
            rotation.Enqueue(slot);
            return slot;
        }

        private Queue<int> SlotsFor(FormationClass troopClass) => Interleave(formations
            .Where(formation => !formation.IsUnassigned && formation.Class.GetFormationClasses().Contains(troopClass))
            .SelectMany(formation => Enumerable.Repeat(formation.Slot, Math.Max(1, formation.Agents?.Length ?? 0))));
    }

    // Space each slot's share through the whole wave, including waves smaller than the fielded army.
    private static Queue<int> Interleave(IEnumerable<int> split)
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
