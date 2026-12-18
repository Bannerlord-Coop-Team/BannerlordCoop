using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

public interface IArmyDeployment : IDisposable
{
    BattleArmy Army { get; }
    bool IsLeader { get; }
    bool CanEdit { get; }
    bool CanClaim { get; }
    IArmyDeploymentView View { get; }
    void LayoutChanged(int rebuiltSlot = -1, bool reset = false);
    void RequestClaim(int slot, bool captain);
    bool IsPlayerHero(Agent agent);
    bool IsRosterReady { get; }
    bool Contains(Agent agent);
    void Bind(OrderOfBattleVM view);
    void RegisterPuppet(Guid id);
    void OpenLayout();
    void Flush(float dt);
    void CatchUp(string controllerId);
    void OnHostAssigned();
}

/// <summary>Shares the fielded roster within one army. Only its leader distributes troops between slots.</summary>
public class ArmyDeployment : IArmyDeployment
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private readonly HashSet<string> departed = new();
    private float pendingSeconds;
    private readonly IPlayerManager players;
    private readonly IHostEpochPolicy epochs;
    private readonly Dictionary<string, NetworkArmyPlan> plans = new();
    private readonly Dictionary<string, NetworkArmyDeployment> pendingLayouts = new();
    private readonly int[] generations = new int[8];
    private BattleArmy[] armies = Array.Empty<BattleArmy>();
    private NetworkArmyDeployment layout;
    private bool open;
    private bool dirty;
    private bool disposed;

    public BattleArmy Army { get; private set; }
    public IArmyDeploymentView View { get; private set; }
    public bool CanClaim => open && !disposed && plans.TryGetValue(Army.LeaderId, out var plan)
        && plan.HostEpoch == session.HostEpoch;
    public bool CanEdit => IsLeader && open && !disposed;
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsRosterReady => waitingFor.Count == 0 && pendingAgents.Count == 0;

    public ArmyDeployment(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IAgentFormationAssigner assigner, IPlayerManager players, IHostEpochPolicy epochs)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.assigner = assigner;
        this.players = players;
        this.epochs = epochs;
        broker.Subscribe<PlayerEnteredBattle>(Handle_Entered);
        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<MissionPeerLeft>(Handle_Left);
        broker.Subscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Subscribe<NetworkArmyDeployment>(Handle_Layout);
        broker.Subscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Subscribe<NetworkArmyPlan>(Handle_Plan);
    }

    public void Dispose()
    {
        disposed = true;
        broker.Unsubscribe<PlayerEnteredBattle>(Handle_Entered);
        broker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Unsubscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Unsubscribe<MissionPeerLeft>(Handle_Left);
        broker.Unsubscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Unsubscribe<NetworkArmyDeployment>(Handle_Layout);
        broker.Unsubscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Unsubscribe<NetworkArmyPlan>(Handle_Plan);
    }

    private void Handle_Entered(MessagePayload<PlayerEnteredBattle> payload)
    {
        if (Army != null) return;
        armies = payload.What.Armies ?? Array.Empty<BattleArmy>();
        Army = armies.FirstOrDefault(a => a.Controllers.Contains(session.OwnControllerId));
        if (Army == null) return;

        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id)) waitingFor.Add(id);
    }

    public bool Contains(Agent agent) => Army != null && agent.Origin is CoopAgentOrigin origin
        && Army.MapEventPartyIds.Contains(origin.MapEventPartyId);

    // Reliable delivery orders the batches, but team setup and the render budget can still defer registration.
    private void Handle_Roster(MessagePayload<NetworkArmyRoster> payload)
    {
        GameThread.RunSafe(() =>
        {
            var roster = payload.What;
            if (disposed || roster.InstanceId != session.InstanceId || !waitingFor.Remove(roster.ControllerId)) return;
            foreach (var id in roster.Agents ?? Array.Empty<Guid>())
                if (!registry.TryGetAgentInfo(id, out _)) pendingAgents[id] = roster.ControllerId;
        }, context: nameof(Handle_Roster));
    }

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Depart(string instanceId, string controllerId)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || instanceId != session.InstanceId || !armies.Any(a => a.Controllers.Contains(controllerId))) return;
            departed.Add(controllerId);
            waitingFor.Remove(controllerId);
            foreach (var id in pendingAgents.Where(p => p.Value == controllerId).Select(p => p.Key).ToArray())
                pendingAgents.Remove(id);
        }, context: nameof(Depart));
    }

    public void Bind(OrderOfBattleVM view)
    {
        View = new ArmyDeploymentView(view, this, registry);
    }

    public void RegisterPuppet(Guid id) => pendingAgents.Remove(id);

    public void OpenLayout()
    {
        open = true;
        View?.RefreshPermissions();
        if (IsLeader) dirty = true;
        else if (plans.TryGetValue(Army.LeaderId, out var plan)) ApplyLayout(plan);
    }

    private void Handle_FormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        if (CanEdit && Contains(payload.What.Agent)) dirty = true;
    }

    public void LayoutChanged(int rebuiltSlot = -1, bool reset = false)
    {
        if (!CanEdit) return;
        if (reset)
        {
            for (int i = 0; i < generations.Length; i++) generations[i]++;
        }
        else if (rebuiltSlot >= 0) generations[rebuiltSlot]++;
        dirty = true;
    }

    public bool IsPlayerHero(Agent agent) => agent?.Character is CharacterObject character && character.IsHero
        && players.TryGetPlayer(character.HeroObject, out var player) && Army.Controllers.Contains(player.ControllerId);

    public void Flush(float dt)
    {
        // Once every owner has sent its final batch, a missing puppet is a local spawn failure, not a slow peer.
        if (waitingFor.Count == 0 && pendingAgents.Count > 0 && (pendingSeconds += dt) >= 15f)
        {
            LogManager.GetLogger<ArmyDeployment>().Error("Could not field army agents {Agents}", pendingAgents.Keys);
            pendingAgents.Clear();
            Mission.Current.EndMission();
            return;
        }
        if (!dirty || disposed || string.IsNullOrEmpty(session.HostControllerId)) return;
        var slots = new Dictionary<int, List<Guid>>();
        foreach (var controller in Army.Controllers)
        {
            foreach (var info in registry.GetAgents(controller))
            {
                var agent = info.Agent;
                if (agent == null || agent.IsMount || !agent.IsActive() || !Contains(agent)) continue;
                int slot = (int?)agent.Formation?.FormationIndex ?? -1;
                if (slot >= generations.Length) continue;
                if (!slots.TryGetValue(slot, out var ids))
                {
                    ids = new List<Guid>();
                    slots.Add(slot, ids);
                }
                ids.Add(info.AgentId);
            }
        }

        if (View != null)
        {
            for (int slot = 0; slot < View.SlotCount; slot++)
                if (!slots.ContainsKey(slot)) slots.Add(slot, new List<Guid>());
        }

        var formations = slots.Select(pair => pair.Key < 0 || View == null
            ? new ArmyFormation(pair.Key, pair.Value.ToArray(), DeploymentFormationClass.Unset, 0)
            : View.Capture(pair.Key, pair.Value.ToArray(), generations[pair.Key])).ToArray();
        layout = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1, formations);
        dirty = false;
        if (session.IsLocalHost) AcceptLayout(layout);
        else network.Send(session.HostControllerId, layout);
    }

    public void RequestClaim(int slot, bool captain)
    {
        if (!CanClaim || !registry.TryGetHeroAgentInfo(Hero.MainHero, out var hero)) return;
        if (dirty) Flush(0);
        var target = layout?.Formations?.FirstOrDefault(f => f.Slot == slot);
        if (slot >= 0 && target == null) return;

        var claim = new ArmyClaim(session.OwnControllerId, hero.AgentId, slot, target?.Generation ?? 0, captain);
        var request = new NetworkArmyClaimRequest(session.InstanceId, Army.LeaderId, session.HostEpoch, claim);
        if (session.IsLocalHost) AcceptClaim(request);
        else network.Send(session.HostControllerId, request);
    }

    public void CatchUp(string controllerId)
    {
        if (session.IsLocalHost)
        {
            foreach (var army in armies)
                if (army.Controllers.Contains(controllerId) && plans.TryGetValue(army.LeaderId, out var plan))
                    network.Send(controllerId, plan);
        }
        else if (IsLeader && layout != null && session.IsHostController(controllerId))
            network.Send(controllerId, layout);
    }

    public void OnHostAssigned()
    {
        foreach (var pending in pendingLayouts.Values)
            if (session.IsLocalHost) AcceptLayout(pending);
        pendingLayouts.Clear();
        View?.RefreshPermissions();
    }

    private void Handle_Layout(MessagePayload<NetworkArmyDeployment> payload) =>
        GameThread.RunSafe(() => AcceptLayout(payload.What), context: nameof(Handle_Layout));

    private void AcceptLayout(NetworkArmyDeployment next)
    {
        if (disposed || next.InstanceId != session.InstanceId || departed.Contains(next.LeaderId)) return;
        // The leader may learn the election before the host receives the server's assignment.
        if (session.HostControllerId == null)
        {
            pendingLayouts[next.LeaderId] = next;
            return;
        }
        if (!session.IsLocalHost) return;
        var army = armies.FirstOrDefault(a => a.LeaderId == next.LeaderId);
        if (army == null) return;
        plans.TryGetValue(next.LeaderId, out var current);
        if (next.Revision <= (current?.Layout.Revision ?? 0)) return;

        var claims = current?.Claims ?? Array.Empty<ArmyClaim>();
        Publish(army, next, claims.Where(c => MatchesSlot(next, c)).ToArray());
    }

    private void Handle_Claim(MessagePayload<NetworkArmyClaimRequest> payload) =>
        GameThread.RunSafe(() => AcceptClaim(payload.What), context: nameof(Handle_Claim));

    private void AcceptClaim(NetworkArmyClaimRequest request)
    {
        if (disposed || !session.IsLocalHost || request.InstanceId != session.InstanceId
            || request.HostEpoch != session.HostEpoch || !plans.TryGetValue(request.LeaderId, out var current)) return;
        var army = armies.First(a => a.LeaderId == request.LeaderId);
        var claim = request.Claim;
        if (departed.Contains(claim.ControllerId) || !army.Controllers.Contains(claim.ControllerId)) return;
        if (claim.Slot >= 0 && !MatchesSlot(current.Layout, claim)) return;

        var claims = new List<ArmyClaim>(current.Claims ?? Array.Empty<ArmyClaim>());
        claims.RemoveAll(c => c.ControllerId == claim.ControllerId || (claim.Captain && c.Captain && c.Slot == claim.Slot));
        if (claim.Slot >= 0) claims.Add(claim);
        Publish(army, current.Layout, claims.ToArray());
    }

    private static bool MatchesSlot(NetworkArmyDeployment layout, ArmyClaim claim) =>
        layout.Formations?.Any(f => f.Slot == claim.Slot && f.Generation == claim.Generation
            && f.Class != DeploymentFormationClass.Unset) == true;

    private void Publish(BattleArmy army, NetworkArmyDeployment accepted, ArmyClaim[] claims)
    {
        plans.TryGetValue(army.LeaderId, out var previous);
        // Displacement is permanent, including if the leader leaves before echoing the replacement.
        foreach (var slot in accepted.Formations ?? Array.Empty<ArmyFormation>())
            if (slot.Captain != Guid.Empty && claims.Any(c => c.Captain && c.Slot == slot.Slot))
                slot.Captain = Guid.Empty;
        var plan = new NetworkArmyPlan(accepted, session.HostEpoch, (previous?.Revision ?? 0) + 1, claims);
        Receive(plan);
        foreach (var id in army.Controllers)
            if (!session.IsOwn(id) && !departed.Contains(id)) network.Send(id, plan);
    }

    private void Handle_Plan(MessagePayload<NetworkArmyPlan> payload) =>
        GameThread.RunSafe(() => Receive(payload.What), context: nameof(Handle_Plan));

    private void Receive(NetworkArmyPlan plan)
    {
        var next = plan.Layout;
        if (disposed || next.InstanceId != session.InstanceId || epochs.IsStale(plan.HostEpoch, session.HostEpoch)) return;
        plans.TryGetValue(next.LeaderId, out var previous);
        if (previous != null && previous.HostEpoch == plan.HostEpoch && previous.Revision >= plan.Revision) return;
        plans[next.LeaderId] = plan;
        if (Army?.LeaderId != next.LeaderId) return;

        bool changed = next.Revision != layout?.Revision;
        if (!IsLeader) layout = next;
        if (!open) return;
        View?.RefreshPermissions();
        if (!IsLeader && changed) ApplyLayout(plan);
        else
        {
            var claims = plan.Claims ?? Array.Empty<ArmyClaim>();
            if (IsLeader) claims = claims.Where(c => c.Generation == generations[c.Slot]).ToArray();
            View?.ApplyClaims(claims);
        }
    }

    private void ApplyLayout(NetworkArmyPlan plan)
    {
        var formations = plan.Layout.Formations ?? Array.Empty<ArmyFormation>();
        var claims = plan.Claims ?? Array.Empty<ArmyClaim>();
        View?.ApplySlots(formations);
        View?.ApplyClaims(claims);
        foreach (var formation in formations)
        {
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                // Filters can redistribute unassigned heroes. A newer host assignment always takes priority.
                if (claims.Any(c => c.AgentId == id)) continue;
                if (!registry.TryGetAgentInfo(id, out var info) || info.Agent == null || !info.Agent.IsActive()) continue;
                if (formation.Slot == -1) info.Agent.Formation = null;
                else if ((int?)info.Agent.Formation?.FormationIndex != formation.Slot) assigner.Assign(info.Agent, formation.Slot);
            }
        }

        View?.Refresh(formations);
    }
}
