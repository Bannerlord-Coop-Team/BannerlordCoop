using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Locations;

/// <summary>Applies a spectator's latest snapshot even when the local spawn batch arrives later.</summary>
internal sealed class LocationFightSpectator
{
    private readonly INetworkAgentRegistry registry;
    private readonly ILocationPuppetSpawner spawner;
    private readonly Dictionary<Guid, LocationFighter> pendingSpawns = new();
    private readonly HashSet<Guid> fallen = new();
    public LocationFightMember[] Members { get; private set; } = Array.Empty<LocationFightMember>();

    public LocationFightSpectator(INetworkAgentRegistry registry, ILocationPuppetSpawner spawner)
    {
        this.registry = registry;
        this.spawner = spawner;
    }

    public bool IsDead(Guid id) => fallen.Contains(id);

    public void ApplyRoster(NetworkLocationFightRoster roster)
    {
        var updated = roster.Members ?? Array.Empty<LocationFightMember>();
        foreach (var old in Members)
            if (!updated.Any(m => m.AgentId == old.AgentId)) pendingSpawns.Remove(old.AgentId);
        Members = updated;
        foreach (var fighter in roster.Results ?? Array.Empty<LocationFighter>())
            ApplyOrBuffer(fighter, borrow: null);
    }

    public void Apply(NetworkLocationFight message, Func<CoopAgentInfo, LocationFighter, bool> borrow)
    {
        foreach (var fighter in message.Fighters)
        {
            if (!message.IsOver) spawner.SetFighting(fighter.AgentId, true);
            ApplyOrBuffer(fighter, message.IsOver ? null : borrow);
        }
    }

    public void Tick(NetworkLocationFight active, Func<CoopAgentInfo, LocationFighter, bool> borrow)
    {
        // The campaign channel can beat both party join info and the budgeted NPC spawn batches.
        if (pendingSpawns.Count == 0) return;
        foreach (var fighter in pendingSpawns.Values.ToArray())
        {
            bool ended = active == null || !active.Fighters.Any(f => f.AgentId == fighter.AgentId);
            if (TryApply(fighter, ended ? null : borrow)) pendingSpawns.Remove(fighter.AgentId);
        }
    }

    private void ApplyOrBuffer(LocationFighter fighter, Func<CoopAgentInfo, LocationFighter, bool> borrow)
    {
        if (fighter.IsCasualty) fallen.Add(fighter.AgentId);
        if (TryApply(fighter, borrow)) pendingSpawns.Remove(fighter.AgentId);
        else pendingSpawns[fighter.AgentId] = fighter;
    }

    private bool TryApply(LocationFighter fighter, Func<CoopAgentInfo, LocationFighter, bool> borrow)
    {
        if (spawner.IsTombstoned(fighter.AgentId)) return true;
        if (fighter.IsCasualty)
        {
            spawner.Despawn(fighter.AgentId, fighter.RemovalReason);
            return true;
        }
        if (fighter.Health <= 0) return true;

        if (!registry.TryGetAgentInfo(fighter.AgentId, out var info)) return false;
        var agent = info.Agent;
        if (agent == null || !agent.IsActive()) return true;

        if (borrow != null && borrow(info, fighter))
        {
            agent.SetTeam(fighter.PlayerSide ? Mission.Current.PlayerTeam : Mission.Current.PlayerEnemyTeam, sync: false);
        }
        agent.HealthLimit = fighter.HealthLimit;
        agent.Health = fighter.Health;
        return true;
    }
}
