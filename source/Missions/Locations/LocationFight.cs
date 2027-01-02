using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations;
using Missions.Messages;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Settlements;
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
    private readonly ILocationAgentBindingMap bindings;
    private readonly ILocationConversationAgentGuard conversations;
    private LocationFightMember[] members = Array.Empty<LocationFightMember>();
    private readonly Dictionary<Guid, LocationDespawnReason> casualties = new();
    private readonly Dictionary<Agent, (Team Team, Guid Id)> oldTeams = new();
    private readonly Dictionary<Guid, LocationFighter> pendingSpawns = new();
    private NetworkLocationFight pending;
    private NetworkLocationFight active;
    private Action<MissionFightHandler.OnFightEndDelegate> start;
    private MissionFightHandler.OnFightEndDelegate finish;
    private MissionFightHandler.OnFightEndDelegate activeFinish;
    private Alley waitingAlley;
    private Action opener;
    private float deadline;
    private const float AdmissionTimeout = 10f;
    private bool disposed;
    public event Action<MissionFightHandler.OnFightEndDelegate> StartRefused;

    public LocationFight(ILocationSession session, INetwork network, IMessageBroker broker,
        INetworkAgentRegistry registry, ILocationPartyAgentMap party, ILocationAuthorityMigrator migrator,
        ILocationPuppetSpawner spawner, ILocationAgentBindingMap bindings, ILocationConversationAgentGuard conversations)
    {
        this.session = session;
        this.network = network;
        this.broker = broker;
        this.registry = registry;
        this.party = party;
        this.migrator = migrator;
        this.spawner = spawner;
        this.bindings = bindings;
        this.conversations = conversations;
        broker.Subscribe<LocationHostMigrated>(Handle_Migration);
        broker.Subscribe<NetworkLocationFightRoster>(Handle_Roster);
        broker.Subscribe<NetworkLocationFightRefused>(Handle_Refused);
        broker.Subscribe<NetworkLocationFight>(Handle_Fight);
    }

    public bool Busy => !disposed && (waitingAlley != null || pending != null || active != null);
    public bool CollectingAlley { get; private set; }
    public bool Starting { get; private set; }

    public void Dispose()
    {
        disposed = true;
        // The native delegate is static and otherwise retains the entire mission after a disconnect.
        if (active != null && session.IsOwn(active.StarterId))
            MissionFightHandler._onFightEnd = null;
        broker.Unsubscribe<LocationHostMigrated>(Handle_Migration);
        broker.Unsubscribe<NetworkLocationFightRoster>(Handle_Roster);
        broker.Unsubscribe<NetworkLocationFightRefused>(Handle_Refused);
        broker.Unsubscribe<NetworkLocationFight>(Handle_Fight);
    }

    public bool CanHit(Agent attacker, Agent victim)
    {
        return active != null && session.IsOwn(active.StarterId) &&
            oldTeams.ContainsKey(victim) && (attacker == null || oldTeams.ContainsKey(attacker));
    }

    // Capture the complete native pass, before any guest can challenge a subset of a spawn batch.
    public void PopulationReady()
    {
        var population = new List<LocationFightMember>();
        var slots = new Dictionary<string, int>();
        foreach (var agent in Mission.Current.Agents)
        {
            if (!agent.IsHuman || !registry.TryGetAgentInfo(agent, out var info) ||
                !bindings.TryGet(info.AgentId, out var binding) || binding.RosterEntry == null) continue;

            var entry = binding.RosterEntry;
            string key = null;
            if (entry.AlleyId != null)
            {
                slots.TryGetValue(entry.AlleyId, out int index);
                slots[entry.AlleyId] = index + 1;
                key = $"alley/{entry.AlleyId}/{index}";
            }
            else if (agent.Character.IsHero) key = "hero/" + entry.CharacterId;
            else if (entry.EntryId != null) key = "entry/" + entry.EntryId;
            if (key != null) population.Add(new LocationFightMember(info.AgentId, key, entry.AlleyId));
        }
        network.SendAll(new NetworkLocationFightRoster(session.InstanceId, population.ToArray()));
    }

    private void Handle_Roster(MessagePayload<NetworkLocationFightRoster> payload)
    {
        var roster = payload.What;
        if (roster.InstanceId != session.InstanceId) return;
        GameThread.RunSafe(() =>
        {
            if (disposed) return;
            var updated = roster.Members ?? Array.Empty<LocationFightMember>();
            foreach (var old in members)
                if (!updated.Any(m => m.AgentId == old.AgentId)) pendingSpawns.Remove(old.AgentId);
            members = updated;
            foreach (var fighter in roster.Results ?? Array.Empty<LocationFighter>())
                ApplyOrBuffer(fighter, ended: true);
        }, context: nameof(Handle_Roster));
    }

    public void Challenge(Alley alley, Action openingHit = null)
    {
        if (Busy || alley == null || !session.HasInstance) return;
        waitingAlley = alley;
        opener = openingHit;
        deadline = Mission.Current.CurrentTime + AdmissionTimeout;
        TryCollectAlley();
    }

    private void TryCollectAlley()
    {
        if (active != null || Agent.Main == null || !Agent.Main.IsActive()) return;
        string alleyId = null;
        foreach (var agent in Mission.Current.Agents)
        {
            if (!agent.IsHuman || agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.MemberOfAlley != waitingAlley)
                continue;
            if (!registry.TryGetAgentInfo(agent, out var info) || !bindings.TryGet(info.AgentId, out var binding)) return;
            alleyId = binding.RosterEntry?.AlleyId;
            if (alleyId == null || !members.Any(m => m.AgentId == info.AgentId && m.AlleyId == alleyId)) return;
        }
        if (alleyId == null) return;
        foreach (var member in members)
        {
            if (member.AlleyId != alleyId || casualties.ContainsKey(member.AgentId)) continue;
            if (!registry.TryGetAgentInfo(member.AgentId, out var info) || info.Agent == null || !info.Agent.IsActive() ||
                info.Agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.MemberOfAlley != waitingAlley) return;
        }

        var alley = waitingAlley;
        waitingAlley = null;
        CollectingAlley = true;
        try
        {
            Mission.Current.GetMissionBehavior<MissionAlleyHandler>().StartCommonAreaBattle(alley);
        }
        finally
        {
            CollectingAlley = false;
            if (pending == null) opener = null;
        }
    }

    private void Handle_Migration(MessagePayload<LocationHostMigrated> payload)
    {
        if (disposed || active == null || payload.What.InstanceId != session.InstanceId) return;
        foreach (var fighter in active.Fighters)
            if (fighter.IsNpc && registry.TryGetAgentInfo(fighter.AgentId, out var info) && info.Agent?.IsActive() == true)
                migrator.TransferNpc(info, active.StarterId);
    }

    public void Request(List<Agent> allies, List<Agent> enemies,
        Action<MissionFightHandler.OnFightEndDelegate> startFight, MissionFightHandler.OnFightEndDelegate endFight)
    {
        if (Busy || !session.HasInstance || Mission.Current.GetMissionBehavior<MissionFightHandler>().IsThereActiveFight())
        {
            StartRefused?.Invoke(endFight);
            return;
        }

        // Some callers collect everybody on the player's team. Never enlist a visiting player's party.
        allies.RemoveAll(IsOtherParty);
        enemies.RemoveAll(IsOtherParty);
        if (allies.Count == 0 || enemies.Count == 0)
        {
            StartRefused?.Invoke(endFight);
            return;
        }

        var fighters = new List<LocationFighter>();
        foreach (var agent in allies.Concat(enemies))
        {
            if (agent == null || !agent.IsActive() || !registry.TryGetAgentInfo(agent, out var info))
            {
                Logger.Warning("[LocationFight] Cannot start with a missing participant in {InstanceId}", session.InstanceId);
                StartRefused?.Invoke(endFight);
                return;
            }
            fighters.Add(new LocationFighter(info.AgentId, allies.Contains(agent), agent.Health, agent.HealthLimit,
                !party.Contains(info.AgentId)));
        }

        deadline = Mission.Current.CurrentTime + AdmissionTimeout;
        start = startFight;
        finish = endFight;
        pending = new NetworkLocationFight(session.InstanceId, Guid.NewGuid(), session.OwnControllerId,
            fighters.ToArray(), LocationFightState.Start);
        network.SendAll(new NetworkRequestLocationFight(pending.InstanceId, pending.FightId, pending.Fighters));
    }

    private bool IsOtherParty(Agent agent)
        => agent != null && registry.TryGetAgentInfo(agent, out var info) &&
           party.Contains(info.AgentId) && !session.IsOwn(info.CurrentAuthority);

    private void Handle_Refused(MessagePayload<NetworkLocationFightRefused> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (!disposed && pending?.FightId == payload.What.FightId) RefusePending("Server refused");
        }, context: nameof(Handle_Refused));
    }

    private void Handle_Fight(MessagePayload<NetworkLocationFight> payload)
    {
        var message = payload.What;
        if (message.InstanceId != session.InstanceId) return;
        GameThread.RunSafe(() =>
        {
            if (disposed || Mission.Current == null || !session.HasInstance || message.Fighters == null) return;
            if (session.IsOwn(message.StarterId))
            {
                if (message.State != LocationFightState.Start || active?.FightId == message.FightId) return;
                if (pending?.FightId == message.FightId) StartGranted(message);
                else network.SendAll(message.WithState(LocationFightState.Cancelled));
                return;
            }

            // A late join can open on Progress. Only a matching result can release an active fight.
            if (message.IsOver && active?.FightId != message.FightId) return;
            if (message.State == LocationFightState.Start && active?.FightId == message.FightId) return;
            active = message;
            bool ended = message.IsOver;
            foreach (var fighter in message.Fighters)
            {
                if (!ended) spawner.SetFighting(fighter.AgentId, true);
                ApplyOrBuffer(fighter, ended);
            }
            if (ended) Release();
        }, context: nameof(Handle_Fight));
    }

    private void StartGranted(NetworkLocationFight message)
    {
        var begin = start;
        var callback = finish;
        var openingHit = opener;
        var handler = Mission.Current.GetMissionBehavior<MissionFightHandler>();
        var previousMode = Mission.Current.Mode;
        ClearRequest();
        activeFinish = callback;
        active = message;
        try
        {
            if (!TryBorrowFighters(message))
            {
                End(LocationFightState.Cancelled);
                StartRefused?.Invoke(callback);
                return;
            }

            Starting = true;
            begin(won =>
            {
                if (disposed || active?.FightId != message.FightId) return;
                End(won ? LocationFightState.Won : LocationFightState.Lost);
                callback?.Invoke(won);
            });
            openingHit?.Invoke();
        }
        catch (Exception error)
        {
            Logger.Error(error, "[LocationFight] Failed to start {FightId} in {InstanceId}", message.FightId, session.InstanceId);
            if (active?.FightId != message.FightId) throw;
            try
            {
                AbortNativeFight(handler, previousMode);
            }
            finally
            {
                End(LocationFightState.Cancelled);
                StartRefused?.Invoke(callback);
            }
            throw;
        }
        finally
        {
            Starting = false;
        }
    }

    private bool TryBorrowFighters(NetworkLocationFight message)
    {
        foreach (var fighter in message.Fighters)
        {
            if (!registry.TryGetAgentInfo(fighter.AgentId, out var info) || info.Agent == null || !info.Agent.IsActive())
                return false;

            var agent = info.Agent;
            oldTeams[agent] = (agent.Team, fighter.AgentId);
            spawner.SetFighting(info.AgentId, true);
            Prepare(agent);
            if (fighter.IsNpc) migrator.TransferNpc(info, message.StarterId);
            // Revive settlement AI first. A pre-existing alarmed group would skip adding the settlement behaviors.
            agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.AddBehaviorGroup<AlarmedBehaviorGroup>();
        }
        return true;
    }

    private static void AbortNativeFight(MissionFightHandler handler, MissionMode previousMode)
    {
        if (!handler.IsThereActiveFight()) return;
        // Startup can fail halfway through caching teams. End only the initialized participants.
        MissionFightHandler._onFightEnd = null;
        handler._finishTimer = null;
        handler._oldMissionMode = previousMode;
        handler._playerSideAgents.RemoveAll(a => !handler._playerSideAgentsOldTeamData.ContainsKey(a));
        handler._opponentSideAgents.RemoveAll(a => !handler._opponentSideAgentsOldTeamData.ContainsKey(a));
        handler.EndFight();
    }

    public void WithdrawPending(MissionFightHandler.OnFightEndDelegate endFight)
    {
        // A late grant is cancelled by Handle_Fight using its original fight id.
        if (pending != null && endFight != null && finish == endFight) ClearRequest();
    }

    public void Cancel(MissionFightHandler.OnFightEndDelegate endFight)
    {
        if (disposed || endFight == null) return;
        WithdrawPending(endFight);
        if (activeFinish != endFight) return;

        var handler = Mission.Current.GetMissionBehavior<MissionFightHandler>();
        try
        {
            // The server cancels from the last progress it saw, including any hits since the last tick.
            Report(LocationFightState.Progress);
            if (handler.IsThereActiveFight()) AbortNativeFight(handler, handler._oldMissionMode);
        }
        finally
        {
            End(LocationFightState.Cancelled);
        }
    }

    private void RefusePending(string reason)
    {
        Logger.Warning("[LocationFight] {Reason} fight {FightId} in {InstanceId}", reason, pending.FightId, session.InstanceId);
        var callback = finish;
        ClearRequest();
        StartRefused?.Invoke(callback);
    }

    private void ClearRequest()
    {
        waitingAlley = null;
        opener = null;
        pending = null;
        start = null;
        finish = null;
    }

    public void Tick()
    {
        if ((pending != null || waitingAlley != null) && Mission.Current.CurrentTime >= deadline)
        {
            if (pending != null)
            {
                network.SendAll(pending.WithState(LocationFightState.Cancelled));
                RefusePending("Timed out waiting for grant of");
            }
            else
            {
                Logger.Warning("[LocationFight] Timed out waiting for alley members in {InstanceId}", session.InstanceId);
                ClearRequest();
            }
        }
        if (waitingAlley != null) TryCollectAlley();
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

    // Agent.Die can deregister the victim before the next health report.
    public void RecordCasualty(Agent agent, LocationDespawnReason reason)
    {
        if (active != null && session.IsOwn(active.StarterId) && oldTeams.TryGetValue(agent, out var fighter))
            casualties[fighter.Id] = reason;
    }

    private void End(LocationFightState state)
    {
        try
        {
            Report(state);
        }
        finally
        {
            Release();
        }
    }

    private void Report(LocationFightState state)
    {
        var changed = ChangedFighters(active.Fighters, casualties, ReadHealth);
        if (changed == null && state == LocationFightState.Progress) return;
        active = new NetworkLocationFight(session.InstanceId, active.FightId, session.OwnControllerId,
            changed ?? active.Fighters, state);
        network.SendAll(active);
    }

    private (float Health, float Limit)? ReadHealth(Guid id)
    {
        if (!registry.TryGetAgentInfo(id, out var info) || info.Agent == null ||
            !info.Agent.IsActive() || info.Agent.Health <= 0) return null;
        return (info.Agent.Health, info.Agent.HealthLimit);
    }

    internal static LocationFighter[] ChangedFighters(LocationFighter[] fighters,
        IReadOnlyDictionary<Guid, LocationDespawnReason> casualties, Func<Guid, (float Health, float Limit)?> readHealth)
    {
        LocationFighter[] changed = null;
        for (int i = 0; i < fighters.Length; i++)
        {
            var previous = fighters[i];
            if (previous.IsCasualty) continue;
            float health = 0;
            float limit = previous.HealthLimit;
            if (!casualties.TryGetValue(previous.AgentId, out var reason))
            {
                var current = readHealth(previous.AgentId);
                if (!current.HasValue) continue;
                (health, limit) = current.Value;
                if (health == previous.Health && limit == previous.HealthLimit) continue;
            }
            changed ??= (LocationFighter[])fighters.Clone();
            changed[i] = new LocationFighter(previous.AgentId, previous.PlayerSide, health, limit, previous.IsNpc, reason);
        }
        return changed;
    }

    private void Prepare(Agent agent)
    {
        conversations.EndConversationWithAgent(agent);
        if (agent.IsUsingGameObject) agent.StopUsingGameObject(isSuccessful: false);
    }

    private void ApplyOrBuffer(LocationFighter fighter, bool ended)
    {
        if (fighter.IsCasualty) casualties[fighter.AgentId] = fighter.RemovalReason;
        if (ApplySpectator(fighter, ended)) pendingSpawns.Remove(fighter.AgentId);
        else pendingSpawns[fighter.AgentId] = fighter;
    }

    private bool ApplySpectator(LocationFighter fighter, bool ended)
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

        if (!ended && !oldTeams.ContainsKey(agent))
        {
            oldTeams.Add(agent, (agent.Team, fighter.AgentId));
            Prepare(agent);
            if (fighter.IsNpc) migrator.TransferNpc(info, active.StarterId);
            agent.SetTeam(fighter.PlayerSide ? Mission.Current.PlayerTeam : Mission.Current.PlayerEnemyTeam, sync: false);
        }
        agent.HealthLimit = fighter.HealthLimit;
        agent.Health = fighter.Health;
        return true;
    }

    private void Release()
    {
        Logger.Information("[LocationFight] {FightId} {State}", active.FightId, active.State);
        foreach (var fighter in active.Fighters) spawner.SetFighting(fighter.AgentId, false);
        foreach (var pair in oldTeams)
        {
            var agent = pair.Key;
            if (!registry.TryGetAgentInfo(agent, out var info) || info.Agent == null || !agent.IsActive()) continue;
            if (!session.IsOwn(active.StarterId))
                agent.SetTeam(pair.Value.Team, sync: false);
            if (!party.Contains(info.AgentId) && session.HostControllerId != null)
                migrator.TransferNpc(info, session.HostControllerId);
        }
        oldTeams.Clear();
        activeFinish = null;
        active = null;
    }
}
