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

    public void Record(NetworkLocationFight fight)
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
        // Even a start racing the final spawn batch must include every surviving member of that alley.
        foreach (var alley in members.Where(m => m.AlleyId != null).GroupBy(m => m.AlleyId))
            if (alley.Any(m => ids.Contains(m.AgentId)) && alley.Any(m => !ids.Contains(m.AgentId) && !IsDead(m.AgentId)))
                return false;
        return true;
    }

    private bool IsDead(Guid id) => results.TryGetValue(id, out var result) && result.IsCasualty;
}
