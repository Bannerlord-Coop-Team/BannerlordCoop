using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Locations;

/// <summary>Game-thread state for the lifetime of one occupied instance, including gaps between hosts.</summary>
internal sealed class LocationFightHistory
{
    private LocationFightMember[] members = Array.Empty<LocationFightMember>();
    private readonly Dictionary<Guid, LocationFighter> results = new();
    private readonly Dictionary<string, LocationFighter> bySlot = new();

    private readonly Dictionary<Guid, LocationFighter> originals = new();
    public NetworkLocationFight Active { get; private set; }

    public NetworkLocationFight TryStart(NetworkRequestLocationFight request, string controllerId, bool ready)
    {
        if (!ready || Active != null || request.Fighters == null || !CanStart(request.Fighters)) return null;

        originals.Clear();
        foreach (var fighter in request.Fighters) originals[fighter.AgentId] = fighter;
        Active = new NetworkLocationFight(request.InstanceId, request.FightId, controllerId,
            request.Fighters, LocationFightState.Start);
        return Active;
    }

    public NetworkLocationFight Apply(NetworkLocationFight fight)
    {
        if (fight.State == LocationFightState.Start || Active?.FightId != fight.FightId ||
            Active.StarterId != fight.StarterId) return null;
        if (fight.State == LocationFightState.Cancelled) return Cancel();

        Record(fight);
        Active = fight.IsOver ? null : fight;
        return fight;
    }

    public NetworkLocationFight Cancel()
    {
        // Timeouts carry the original request. Roll back temporary limits on the latest snapshot only.
        var cancelled = Active.WithState(LocationFightState.Cancelled);
        if (Active.State == LocationFightState.Progress)
        {
            var fighters = Array.ConvertAll(Active.Fighters, RestoreHealth);
            cancelled = new NetworkLocationFight(Active.InstanceId, Active.FightId, Active.StarterId,
                fighters, LocationFightState.Cancelled);
            Record(cancelled);
        }
        Active = null;
        return cancelled;
    }

    private LocationFighter RestoreHealth(LocationFighter fighter)
    {
        if (fighter.IsCasualty || !originals.TryGetValue(fighter.AgentId, out var original) ||
            original.HealthLimit == fighter.HealthLimit) return fighter;

        return new LocationFighter(fighter.AgentId, fighter.PlayerSide, original.Health, original.HealthLimit,
            fighter.IsNpc, fighter.RemovalReason);
    }

    public static string SlotKey(string alleyId, int index, bool isHero, string characterId, string entryId)
    {
        if (alleyId != null) return $"alley/{alleyId}/{index}";
        if (isHero) return "hero/" + characterId;
        return entryId == null ? null : "entry/" + entryId;
    }

    public void Populate(LocationFightMember[] population)
    {
        // A fresh population replaces the previous mission ids. Preserve the slot outcomes.
        foreach (var old in members) results.Remove(old.AgentId);
        members = population ?? Array.Empty<LocationFightMember>();
        foreach (var member in members)
        {
            if (bySlot.TryGetValue(member.Key, out var previous))
                results[member.AgentId] = new LocationFighter(member.AgentId, previous.PlayerSide,
                    previous.Health, previous.HealthLimit, isNpc: true, removalReason: previous.RemovalReason);
        }
    }

    private void Record(NetworkLocationFight fight)
    {
        foreach (var fighter in fight.Fighters)
        {
            if (!fighter.IsNpc) continue;
            results[fighter.AgentId] = fighter;
            var member = Array.Find(members, m => m.AgentId == fighter.AgentId);
            if (member.Key != null) bySlot[member.Key] = fighter;
        }
    }

    public NetworkLocationFightRoster Snapshot(string instanceId) => new(instanceId, members, results.Values.ToArray());

    public bool CanStart(LocationFighter[] fighters)
    {
        var ids = new HashSet<Guid>(fighters.Select(f => f.AgentId));
        if (ids.Any(IsDead)) return false;
        // A fight can also include the player and companions. Check only the alleys represented.
        foreach (var alley in members.Where(m => m.AlleyId != null).GroupBy(m => m.AlleyId))
        {
            var challenged = new HashSet<Guid>(alley.Select(m => m.AgentId).Where(ids.Contains));
            if (challenged.Count > 0 && !HasWholeAlley(alley, alley.Key, challenged, IsDead)) return false;
        }
        return true;
    }

    internal static bool HasWholeAlley(IEnumerable<LocationFightMember> members, string alleyId,
        HashSet<Guid> presentIds, Func<Guid, bool> isDead)
    {
        var survivors = new HashSet<Guid>(members.Where(m => m.AlleyId == alleyId && !isDead(m.AgentId))
            .Select(m => m.AgentId));
        // Set equality excludes unlisted local thugs and requires every surviving host slot to be present.
        return survivors.Count > 0 && survivors.SetEquals(presentIds);
    }

    private bool IsDead(Guid id) => results.TryGetValue(id, out var result) && result.IsCasualty;
}
