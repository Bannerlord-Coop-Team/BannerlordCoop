using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using Missions.Messages;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Locations;

/// <summary>Runs the granted fight on its starter. Other clients animate the same agents without running the callback.</summary>
internal sealed class LocationFight : ILocationFight, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationFight>();
    private readonly ILocationSession session;
    private readonly INetwork network;
    private readonly IMessageBroker broker;
    private readonly INetworkAgentRegistry registry;
    private readonly ILocationPartyAgentMap party;
    private readonly ILocationAuthorityMigrator migrator;
    private readonly ILocationPuppetSpawner spawner;
    private readonly Dictionary<Agent, Team> oldTeams = new();
    private readonly Dictionary<Guid, LocationFighter> pendingSpawns = new();
    private NetworkLocationFight pending;
    private NetworkLocationFight active;
    private Action<MissionFightHandler.OnFightEndDelegate> start;
    private MissionFightHandler.OnFightEndDelegate finish;
    private bool disposed;

    public LocationFight(ILocationSession session, INetwork network, IMessageBroker broker,
        INetworkAgentRegistry registry, ILocationPartyAgentMap party, ILocationAuthorityMigrator migrator,
        ILocationPuppetSpawner spawner)
    {
        this.session = session;
        this.network = network;
        this.broker = broker;
        this.registry = registry;
        this.party = party;
        this.migrator = migrator;
        this.spawner = spawner;
        broker.Subscribe<NetworkLocationFight>(Handle_Fight);
    }

    public bool Busy => pending != null || active != null;
    public bool Starting { get; private set; }

    public void Dispose()
    {
        disposed = true;
        // The native delegate is static and otherwise retains the entire mission after a disconnect.
        if (active != null && session.IsOwn(active.StarterId))
            MissionFightHandler._onFightEnd = null;
        broker.Unsubscribe<NetworkLocationFight>(Handle_Fight);
    }

    public bool CanHit(Agent attacker, Agent victim)
    {
        return active != null && session.IsOwn(active.StarterId) &&
            oldTeams.ContainsKey(victim) && (attacker == null || oldTeams.ContainsKey(attacker));
    }

    public void Request(List<Agent> allies, List<Agent> enemies,
        Action<MissionFightHandler.OnFightEndDelegate> startFight, MissionFightHandler.OnFightEndDelegate endFight)
    {
        if (Busy || !session.HasInstance) return;

        // Some callers collect everybody on the player's team. Never enlist a visiting player's party.
        allies.RemoveAll(IsOtherParty);
        enemies.RemoveAll(IsOtherParty);
        if (allies.Count == 0 || enemies.Count == 0) return;

        var fighters = new List<LocationFighter>();
        foreach (var agent in allies.Concat(enemies))
        {
            if (agent == null || !agent.IsActive() || !registry.TryGetAgentInfo(agent, out var info))
            {
                Logger.Warning("[LocationFight] Cannot start with a missing participant in {InstanceId}", session.InstanceId);
                return;
            }
            fighters.Add(new LocationFighter(info.AgentId, allies.Contains(agent), agent.Health, agent.HealthLimit));
        }

        start = startFight;
        finish = endFight;
        pending = new NetworkLocationFight(session.InstanceId, Guid.NewGuid(), session.OwnControllerId,
            fighters.ToArray(), LocationFightState.Start);
        network.SendAll(pending);
    }

    private bool IsOtherParty(Agent agent)
        => agent != null && registry.TryGetAgentInfo(agent, out var info) &&
           party.Contains(info.AgentId) && !session.IsOwn(info.CurrentAuthority);

    private void Handle_Fight(MessagePayload<NetworkLocationFight> payload)
    {
        var message = payload.What;
        if (message.InstanceId != session.InstanceId) return;
        GameThread.RunSafe(() =>
        {
            if (disposed || Mission.Current == null || !session.HasInstance || message.Fighters == null) return;
            if (message.State == LocationFightState.Denied)
            {
                if (pending?.FightId == message.FightId) ClearRequest();
                return;
            }

            if (message.State == LocationFightState.Start)
            {
                if (active?.FightId == message.FightId) return;
                if (session.IsOwn(message.StarterId))
                {
                    if (pending?.FightId == message.FightId) StartGranted(message);
                    return;
                }
                ClearRequest();
            }
            else if (active?.FightId != message.FightId || session.IsOwn(message.StarterId))
            {
                return;
            }

            active = message;
            bool ended = message.State != LocationFightState.Start && message.State != LocationFightState.Progress;
            foreach (var fighter in message.Fighters)
            {
                if (ApplySpectator(fighter, ended))
                    pendingSpawns.Remove(fighter.AgentId);
                else
                    pendingSpawns[fighter.AgentId] = fighter;
            }
            if (ended) Release();
        }, context: nameof(Handle_Fight));
    }

    private void StartGranted(NetworkLocationFight message)
    {
        var begin = start;
        var callback = finish;
        ClearRequest();
        active = message;
        try
        {
            foreach (var fighter in message.Fighters)
            {
                if (!registry.TryGetAgentInfo(fighter.AgentId, out var info) || info.Agent == null || !info.Agent.IsActive())
                {
                    Report(LocationFightState.Cancelled);
                    return;
                }

                var agent = info.Agent;
                oldTeams[agent] = agent.Team;
                if (party.Contains(info.AgentId)) continue;
                SetAuthority(info, message.StarterId);
                if (agent.IsUsingGameObject) agent.StopUsingGameObject(isSuccessful: false);
                // Vanilla ForceAgentForFight assumes the group exists, including on former puppets.
                agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.AddBehaviorGroup<AlarmedBehaviorGroup>();
            }

            Starting = true;
            begin(won =>
            {
                if (disposed || active?.FightId != message.FightId) return;
                Report(won ? LocationFightState.Won : LocationFightState.Lost);
                callback?.Invoke(won);
            });
        }
        catch
        {
            if (active != null) Report(LocationFightState.Cancelled);
            throw;
        }
        finally
        {
            Starting = false;
        }
    }

    private void ClearRequest()
    {
        pending = null;
        start = null;
        finish = null;
    }

    public void Tick()
    {
        if (active != null && session.IsOwn(active.StarterId))
            Report(LocationFightState.Progress);

        // The campaign channel can beat both party join info and the budgeted NPC spawn batches.
        if (pendingSpawns.Count == 0) return;
        foreach (var fighter in pendingSpawns.Values.ToArray())
        {
            bool ended = active == null || !active.Fighters.Any(f => f.AgentId == fighter.AgentId);
            if (ApplySpectator(fighter, ended)) pendingSpawns.Remove(fighter.AgentId);
        }
    }

    private void Report(LocationFightState state)
    {
        var fighters = active.Fighters;
        LocationFighter[] changed = null;
        for (int i = 0; i < fighters.Length; i++)
        {
            var previous = fighters[i];
            if (previous.Health <= 0) continue;
            registry.TryGetAgentInfo(previous.AgentId, out var info);
            var agent = info?.Agent;
            float health = agent != null && agent.IsActive() ? agent.Health : 0;
            float limit = agent?.HealthLimit ?? previous.HealthLimit;
            if (health == previous.Health && limit == previous.HealthLimit) continue;
            changed ??= (LocationFighter[])fighters.Clone();
            changed[i] = new LocationFighter(previous.AgentId, previous.PlayerSide, health, limit);
        }

        if (changed == null && state == LocationFightState.Progress) return;
        active = new NetworkLocationFight(session.InstanceId, active.FightId, session.OwnControllerId,
            changed ?? fighters, state);
        network.SendAll(active);
        if (state != LocationFightState.Progress) Release();
    }

    private bool ApplySpectator(LocationFighter fighter, bool ended)
    {
        if (spawner.IsTombstoned(fighter.AgentId)) return true;
        if (fighter.Health <= 0)
        {
            spawner.Despawn(new[] { fighter.AgentId });
            return true;
        }

        if (!registry.TryGetAgentInfo(fighter.AgentId, out var info)) return false;
        var agent = info.Agent;
        if (agent == null || !agent.IsActive()) return true;

        if (!ended && !oldTeams.ContainsKey(agent))
        {
            oldTeams.Add(agent, agent.Team);
            if (!party.Contains(info.AgentId)) SetAuthority(info, active.StarterId);
            agent.SetTeam(fighter.PlayerSide ? Mission.Current.PlayerTeam : Mission.Current.PlayerEnemyTeam, sync: false);
        }
        agent.HealthLimit = fighter.HealthLimit;
        agent.Health = fighter.Health;
        return true;
    }

    private void Release()
    {
        Logger.Information("[LocationFight] {FightId} {State}", active.FightId, active.State);
        foreach (var pair in oldTeams)
        {
            var agent = pair.Key;
            if (!registry.TryGetAgentInfo(agent, out var info) || info.Agent == null || !agent.IsActive()) continue;
            if (!session.IsOwn(active.StarterId))
                agent.SetTeam(pair.Value, sync: false);
            if (!party.Contains(info.AgentId) && session.HostControllerId != null)
                SetAuthority(info, session.HostControllerId);
        }
        oldTeams.Clear();
        active = null;
    }

    private void SetAuthority(CoopAgentInfo info, string controllerId)
    {
        if (info.CurrentAuthority == controllerId) return;
        // The host epoch still belongs to the population. Borrow only these fighters, keeping their movement ids.
        if (!registry.TryTransferAuthority(controllerId, info.AgentId, info.AuthorityRevision)) return;
        if (session.IsOwn(controllerId))
            migrator.ReviveSettlementAi(info.Agent, info.AgentId, reconnectPointUse: false);
        else
            info.Agent.Controller = AgentControllerType.None;
    }
}
