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
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

public interface IArmyDeployment : IDisposable
{
    BattleArmy Army { get; }
    bool IsLeader { get; }
    bool CanEdit { get; }
    bool CanClaim { get; }
    bool CanReady { get; }
    bool CanFinish { get; }
    bool IsActive { get; }
    bool WaitingForArmies { get; }
    IArmyCommand Command { get; }
    void RequestReady();
    void OnFallen(Agent agent);
    void SendHealth(Agent agent, float damage);
    IArmyDeploymentView View { get; }
    void LayoutChanged(int rebuiltSlot = -1, bool reset = false);
    void RequestClaim(int slot, bool captain);
    bool IsPlayerHero(Agent agent);
    bool IsRosterReady { get; }
    bool Contains(Agent agent);
    bool IsArmyParty(string mapEventPartyId);
    void RequestTransfer(int[] sources, int destination, int count);
    void OnPuppetRegistered(CoopAgentInfo info);
    void Bind(OrderOfBattleVM view);
    void RegisterPuppet(Guid id);
    NetworkArmyRoster CreateRoster(Guid[] agents);
    bool AssignReinforcement(CoopAgentInfo info);
    bool RevealHostTroops { get; }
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
    private readonly ICoopMissionComponent mission;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IArmyReserves reserves;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private readonly HashSet<string> departed = new();
    private readonly HashSet<string> unavailable = new();
    private readonly HashSet<string> fallen = new();
    private readonly Dictionary<Guid, float> pendingHealth = new();
    private readonly HashSet<Guid> transferRequests = new();
    private readonly HashSet<string> recovering = new();
    private readonly HashSet<string> awaitingApplication = new();
    private readonly Dictionary<string, IArmyCommand> commands = new();
    private int recoveryEpoch;
    private bool starting;
    private bool finished;
    private string fallbackInquiry;
    private float pendingSeconds;
    private readonly IPlayerManager players;
    private readonly IHostEpochPolicy epochs;
    private readonly Dictionary<string, NetworkArmyPlan> plans = new();
    private readonly Dictionary<string, NetworkArmyPlan> futurePlans = new();
    private readonly Dictionary<string, NetworkArmyDeployment> pendingLayouts = new();
    private readonly int[] generations = new int[8];
    private BattleArmy[] armies = Array.Empty<BattleArmy>();
    private NetworkArmyDeployment layout;
    private bool open;
    private bool dirty;
    private bool disposed;
    private bool applyingHealth;

    public BattleArmy Army { get; private set; }
    public IArmyDeploymentView View { get; private set; }
    public IArmyCommand Command => Army == null ? null : commands[Army.LeaderId];
    public bool CanClaim => open && !disposed && !starting && HasCurrentLayout(Army);
    public bool CanEdit => IsLeader && open && !disposed && !starting;
    public bool CanReady => CanClaim && (IsLeader || CanTakeOver(Army));
    public bool CanFinish { get; private set; }
    public bool IsActive => Army != null && plans.TryGetValue(Army.LeaderId, out var current)
        && current.Phase == ArmyPlanPhase.Active;
    public bool WaitingForArmies => armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
        || plan.Phase != ArmyPlanPhase.Active);

    private bool HasCurrentLayout(BattleArmy army) => recovering.Count == 0
        && plans.TryGetValue(army.LeaderId, out var plan) && plan.HostEpoch == session.HostEpoch
        && plan.Phase == ArmyPlanPhase.Editing;

    private bool CanTakeOver(BattleArmy army) => session.IsLocalHost && departed.Contains(army.LeaderId)
        && HasCurrentLayout(army);
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsRosterReady => waitingFor.Count == 0 && pendingAgents.Count == 0;

    public ArmyDeployment(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        ICoopMissionComponent mission, IAgentFormationAssigner assigner, IPlayerManager players, IHostEpochPolicy epochs,
        ICasualtyAttributionMap casualties)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.mission = mission;
        registry = mission.AgentRegistry;
        this.assigner = assigner;
        this.players = players;
        reserves = new ArmyReserves(registry, casualties);
        this.epochs = epochs;
        broker.Subscribe<PlayerEnteredBattle>(Handle_Entered);
        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<MissionPeerLeft>(Handle_Left);
        broker.Subscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Subscribe<NetworkArmyDeployment>(Handle_Layout);
        broker.Subscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Subscribe<NetworkArmyPlan>(Handle_Plan);
        broker.Subscribe<NetworkArmyReport>(Handle_Report);
        broker.Subscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Subscribe<NetworkMissionPeerEntered>(Handle_Returned);
        broker.Subscribe<NetworkArmyMemberAbsent>(Handle_Absent);
        broker.Subscribe<NetworkArmyHealth>(Handle_Health);
        broker.Subscribe<NetworkArmyTransfer>(Handle_Transfer);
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
        broker.Unsubscribe<NetworkArmyReport>(Handle_Report);
        broker.Unsubscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Unsubscribe<NetworkMissionPeerEntered>(Handle_Returned);
        broker.Unsubscribe<NetworkArmyMemberAbsent>(Handle_Absent);
        broker.Unsubscribe<NetworkArmyHealth>(Handle_Health);
        broker.Unsubscribe<NetworkArmyTransfer>(Handle_Transfer);
        if (fallbackInquiry != null) InformationManager.HideInquiry();
        View = null;
    }

    private void Handle_Entered(MessagePayload<PlayerEnteredBattle> payload)
    {
        if (armies.Length != 0) return;
        armies = payload.What.Armies ?? Array.Empty<BattleArmy>();
        foreach (var army in armies)
            commands.Add(army.LeaderId, new ArmyCommand(session, mission, assigner, players, army));
        Army = armies.FirstOrDefault(a => a.Controllers.Contains(session.OwnControllerId));
        if (Army == null) return;

        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id)) waitingFor.Add(id);
    }

    public bool IsArmyParty(string mapEventPartyId) => armies.Any(a => a.MapEventPartyIds.Contains(mapEventPartyId));

    public bool Contains(Agent agent) => Army != null && agent.Origin is CoopAgentOrigin origin
        && Army.MapEventPartyIds.Contains(origin.MapEventPartyId);

    // A host outside the army has no deployment puppets. One surviving member reveals its orphans.
    public bool RevealHostTroops => Army != null && !Army.Controllers.Contains(session.HostControllerId)
        && session.IsOwn(Army.Controllers.FirstOrDefault(id => !departed.Contains(id)));

    public NetworkArmyRoster CreateRoster(Guid[] agents)
    {
        var remaining = CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId)
            .SelectMany(s => s.GetArmyReserves(Army.MapEventPartyIds)).ToArray();
        reserves.Register(remaining);
        return new NetworkArmyRoster(session.InstanceId, session.OwnControllerId, agents, remaining);
    }

    public bool AssignReinforcement(CoopAgentInfo info)
    {
        if (armies.Length == 0 || info.Agent.Origin is not CoopAgentOrigin origin) return false;
        foreach (var army in armies)
        {
            if (!army.MapEventPartyIds.Contains(origin.MapEventPartyId)
                || !plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Active) continue;
            int slot = reserves.GetSlot(origin);
            return commands[army.LeaderId].Assign(info, slot, active: true);
        }
        return false;
    }

    // Reliable delivery orders the batches, but team setup and the render budget can still defer registration.
    private void Handle_Roster(MessagePayload<NetworkArmyRoster> payload)
    {
        GameThread.RunSafe(() =>
        {
            var roster = payload.What;
            if (disposed || roster.InstanceId != session.InstanceId || !waitingFor.Remove(roster.ControllerId)) return;
            reserves.Register(roster.Reserves);
            foreach (var id in roster.Agents ?? Array.Empty<Guid>())
                if (!registry.TryGetAgentInfo(id, out _)) pendingAgents[id] = roster.ControllerId;
        }, context: nameof(Handle_Roster));
    }

    private void Handle_Absent(MessagePayload<NetworkArmyMemberAbsent> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Depart(string instanceId, string controllerId)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || instanceId != session.InstanceId || !armies.Any(a => a.Controllers.Contains(controllerId))) return;
            if (!departed.Add(controllerId)) return;
            unavailable.Add(controllerId);
            awaitingApplication.Remove(controllerId);
            if (recovering.Remove(controllerId) && recovering.Count == 0) CompleteRecovery();
            TryActivate();
            RefreshPermissions();
            RefreshLiveAuthority();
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
        if (plans.TryGetValue(Army.LeaderId, out var plan))
        {
            Restore(plan);
            ApplyDecision(plan);
        }
        else if (IsLeader) dirty = true;
        RefreshPermissions();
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

    public bool IsPlayerHero(Agent agent) => Command?.IsPlayerHero(agent) == true;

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
        foreach (var controller in registry.GetControllerIds())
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
        layout = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1, formations, starting,
            reserves.Split(formations));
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
            // A peer still loading during succession may have missed the request. Collect its
            // last plan before sending a potentially older copy from this host.
            if (recovering.Contains(controllerId))
            {
                network.Send(controllerId, new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, recoveryEpoch));
                return;
            }
            foreach (var army in armies)
                if (plans.TryGetValue(army.LeaderId, out var plan)
                    && (plan.Phase == ArmyPlanPhase.Active || army.Controllers.Contains(controllerId)))
                    network.Send(controllerId, new NetworkArmyPlan(plan.Layout, plan.HostEpoch, plan.Revision,
                        plan.Claims, plan.Phase, departed.ToArray(), fallen.ToArray(), plan.Transfers));
        }
        else if (IsLeader && !finished && layout != null && session.IsHostController(controllerId))
            network.Send(controllerId, layout);
    }

    public void RequestReady()
    {
        if (!CanReady) return;
        if (!IsLeader)
        {
            FreezeFallback(Army);
            return;
        }

        // Take a fresh snapshot even if the final slider change and Ready ran in the same frame.
        starting = true;
        View?.LockLayout();
        dirty = true;
        Flush(0);
        RefreshPermissions();
    }

    private void FreezeFallback(BattleArmy army)
    {
        if (disposed || !CanTakeOver(army)) return;
        var plan = plans[army.LeaderId];
        Publish(army, plan.Layout, plan.Claims, ArmyPlanPhase.Frozen);
    }

    private void RefreshPermissions()
    {
        View?.RefreshPermissions();
        var other = armies.FirstOrDefault(a => a != Army && CanTakeOver(a));
        if (fallbackInquiry == other?.LeaderId) return;
        if (fallbackInquiry != null) InformationManager.HideInquiry();
        fallbackInquiry = other?.LeaderId;
        if (other == null) return;
        var ready = new TextObject("{=SYYOSOoa}Ready").ToString();
        InformationManager.ShowInquiry(new InquiryData(
            new TextObject("{=str_coop_army_fallback}Army leader disconnected").ToString(),
            new TextObject("{=str_coop_army_start}Start the battle with the last confirmed deployment?").ToString(),
            true, false, ready, null, () =>
            {
                fallbackInquiry = null;
                FreezeFallback(other);
            }, null));
    }

    private void Handle_Returned(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        GameThread.RunSafe(() =>
        {
            var peer = payload.What;
            if (disposed || peer.InstanceId != session.InstanceId || !departed.Remove(peer.ControllerId)) return;
            if (!fallen.Contains(peer.ControllerId)) unavailable.Remove(peer.ControllerId);
            RefreshPermissions();
            RefreshLiveAuthority();
        }, context: nameof(Handle_Returned));
    }

    public void SendHealth(Agent agent, float damage)
    {
        if (disposed || applyingHealth || armies.Length == 0 || WaitingForArmies
            || !registry.TryGetAgentInfo(agent, out var info) || !session.IsOwn(info.CurrentAuthority)) return;
        var rider = agent.IsMount ? agent.RiderAgent : agent;
        if (rider?.Origin is not CoopAgentOrigin origin || !IsArmyParty(origin.MapEventPartyId)) return;
        network.SendAll(new NetworkArmyHealth(session.InstanceId, info.AgentId, agent.Health, damage, info.AuthorityRevision));
    }

    // The outgoing owner's last damage can cross the host decision and the next owner's first hit.
    // Ordered delivery applies each loss once. A spawn already includes damage before its snapshot.
    private void Handle_Health(MessagePayload<NetworkArmyHealth> payload)
    {
        GameThread.RunSafe(() =>
        {
            var update = payload.What;
            if (disposed || update.InstanceId != session.InstanceId || !(update.Health > 0)) return;
            if (registry.TryGetAgentInfo(update.AgentId, out var info)) ApplyHealth(info, info.Agent.Health - update.Damage, update.Revision);
            else if (!pendingHealth.TryGetValue(update.AgentId, out var hp) || update.Health < hp)
                pendingHealth[update.AgentId] = update.Health;
        }, context: nameof(Handle_Health));
    }

    private void ApplyHealth(CoopAgentInfo info, float health, long revision = 0)
    {
        if (!info.Agent.IsActive() || info.Agent.Health <= health) return;
        // The two individually nonlethal hits can be lethal together. Let the current simulator
        // report the death once, using native last-hit attribution, while puppets await its death message.
        if (health < 1)
        {
            if (info.AuthorityRevision >= revision && session.IsOwn(info.CurrentAuthority)) info.Agent.Die(new Blow(-1));
            return;
        }

        applyingHealth = true;
        try { info.Agent.Health = health; }
        finally { applyingHealth = false; }
    }

    public void OnFallen(Agent agent)
    {
        if (armies.Length == 0 || agent?.Character is not CharacterObject character || !character.IsHero
            || !players.TryGetPlayer(character.HeroObject, out var player) || !fallen.Add(player.ControllerId)) return;
        unavailable.Add(player.ControllerId);
        RefreshLiveAuthority();
    }

    private void RefreshLiveAuthority()
    {
        if (!plans.Values.Any(p => p.Phase == ArmyPlanPhase.Active)) return;
        // Let the existing departure handlers finish adoption or withdrawal first.
        GameThread.EnqueueSafe(() =>
        {
            if (disposed) return;
            foreach (var pair in plans)
                if (pair.Value.Phase == ArmyPlanPhase.Active) commands[pair.Key].RefreshAuthority();
        }, context: nameof(RefreshLiveAuthority));
    }

    public void OnHostAssigned()
    {
        if (disposed || armies.Length == 0) return;
        foreach (var copy in futurePlans.Values.ToArray())
        {
            if (copy.HostEpoch > session.HostEpoch) continue;
            futurePlans.Remove(copy.Layout.LeaderId);
            if (copy.HostEpoch == session.HostEpoch) AcceptPlan(copy);
        }
        if (session.IsLocalHost && session.HostEpoch > 1 && recoveryEpoch != session.HostEpoch)
        {
            recoveryEpoch = session.HostEpoch;
            recovering.Clear();
            awaitingApplication.Clear();
            foreach (var id in armies.SelectMany(a => a.Controllers))
                if (!session.IsOwn(id) && !departed.Contains(id)) recovering.Add(id);
            var request = new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, recoveryEpoch);
            if (recovering.Count == 0) CompleteRecovery();
            else foreach (var id in recovering.ToArray()) network.Send(id, request);
        }
        else if (recovering.Count == 0) ReplayPendingLayouts();
        RefreshPermissions();
    }

    private void ReplayPendingLayouts()
    {
        foreach (var pending in pendingLayouts.Values)
            if (session.IsLocalHost) AcceptLayout(pending);
        pendingLayouts.Clear();
    }

    private void Handle_RequestPlan(MessagePayload<NetworkRequestArmyPlan> payload)
    {
        GameThread.RunSafe(() =>
        {
            var request = payload.What;
            if (disposed || Army == null || request.InstanceId != session.InstanceId
                || epochs.IsStale(request.HostEpoch, session.HostEpoch)) return;
            plans.TryGetValue(Army.LeaderId, out var plan);
            if (IsLeader && layout != null && (plan == null || layout.Revision > plan.Layout.Revision))
                network.Send(request.HostId, layout);
            network.Send(request.HostId, new NetworkArmyReport(session.InstanceId, session.OwnControllerId,
                request.HostEpoch, 0, plan));
        }, context: nameof(Handle_RequestPlan));
    }

    private void Handle_Report(MessagePayload<NetworkArmyReport> payload) =>
        GameThread.RunSafe(() => AcceptReport(payload.What), context: nameof(Handle_Report));

    private void AcceptReport(NetworkArmyReport report)
    {
        if (disposed || !session.IsLocalHost || report.InstanceId != session.InstanceId || report.HostEpoch != session.HostEpoch) return;
        var army = armies.FirstOrDefault(a => a.Controllers.Contains(report.ControllerId));
        if (army == null) return;
        plans.TryGetValue(army.LeaderId, out var current);
        if (report.AppliedRevision != 0)
        {
            if (current?.Phase == ArmyPlanPhase.Frozen && current.Revision == report.AppliedRevision
                && awaitingApplication.Remove(report.ControllerId)) TryActivate();
            return;
        }

        if (!recovering.Remove(report.ControllerId)) return;
        var copy = report.LastPlan;
        if (copy != null && (current == null || copy.HostEpoch > current.HostEpoch
            || (copy.HostEpoch == current.HostEpoch && copy.Revision > current.Revision)))
            plans[army.LeaderId] = copy;
        if (recovering.Count == 0) CompleteRecovery();
    }

    private void CompleteRecovery()
    {
        foreach (var army in armies)
            if (plans.TryGetValue(army.LeaderId, out var copy))
                Publish(army, copy.Layout, copy.Claims, copy.Phase);
        ReplayPendingLayouts();
        RefreshPermissions();
        RefreshLiveAuthority();
    }

    private void Handle_Layout(MessagePayload<NetworkArmyDeployment> payload) =>
        GameThread.RunSafe(() => AcceptLayout(payload.What), context: nameof(Handle_Layout));

    private void AcceptLayout(NetworkArmyDeployment next)
    {
        if (disposed || next.InstanceId != session.InstanceId || departed.Contains(next.LeaderId)) return;
        // The leader may learn the election before the host receives the server's assignment.
        if (session.HostControllerId == null || recovering.Count != 0)
        {
            pendingLayouts[next.LeaderId] = next;
            return;
        }
        if (!session.IsLocalHost) return;
        var army = armies.FirstOrDefault(a => a.LeaderId == next.LeaderId);
        if (army == null) return;
        plans.TryGetValue(next.LeaderId, out var current);
        if (next.Revision <= (current?.Layout.Revision ?? 0) || (current != null && current.Phase != ArmyPlanPhase.Editing)) return;

        var claims = current?.Claims ?? Array.Empty<ArmyClaim>();
        Publish(army, next, claims.Where(c => MatchesSlot(next, c)).ToArray(),
            next.Ready ? ArmyPlanPhase.Frozen : ArmyPlanPhase.Editing);
    }

    private void Handle_Claim(MessagePayload<NetworkArmyClaimRequest> payload) =>
        GameThread.RunSafe(() => AcceptClaim(payload.What), context: nameof(Handle_Claim));

    private void AcceptClaim(NetworkArmyClaimRequest request)
    {
        if (disposed || !session.IsLocalHost || request.InstanceId != session.InstanceId
            || request.HostEpoch != session.HostEpoch || !plans.TryGetValue(request.LeaderId, out var current)) return;
        var army = armies.First(a => a.LeaderId == request.LeaderId);
        if (!HasCurrentLayout(army)) return;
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

    public void RequestTransfer(int[] sources, int destination, int count)
    {
        if (disposed || !IsActive || !finished || string.IsNullOrEmpty(session.HostControllerId)) return;
        var request = new NetworkArmyTransfer(session.InstanceId, session.HostEpoch, session.OwnControllerId,
            sources, destination, count);
        if (session.IsLocalHost) AcceptTransfer(request);
        else network.Send(session.HostControllerId, request);
    }

    private void Handle_Transfer(MessagePayload<NetworkArmyTransfer> payload) =>
        GameThread.RunSafe(() => AcceptTransfer(payload.What), context: nameof(Handle_Transfer));

    private void AcceptTransfer(NetworkArmyTransfer request)
    {
        if (disposed || !session.IsLocalHost || request.InstanceId != session.InstanceId
            || request.HostEpoch != session.HostEpoch || recovering.Count != 0
            || !transferRequests.Add(request.RequestId)) return;
        var army = armies.FirstOrDefault(a => a.Controllers.Contains(request.ControllerId));
        if (army == null || !plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Active) return;
        var moves = commands[army.LeaderId].Transfer(request);
        if (moves != null) Publish(army, plan.Layout, plan.Claims, ArmyPlanPhase.Active, moves);
    }

    public void OnPuppetRegistered(CoopAgentInfo info)
    {
        if (pendingHealth.TryGetValue(info.AgentId, out var health))
        {
            pendingHealth.Remove(info.AgentId);
            ApplyHealth(info, health);
        }
        foreach (var command in commands.Values) command.ApplyPending(info);
    }

    private void Publish(BattleArmy army, NetworkArmyDeployment accepted, ArmyClaim[] claims,
        ArmyPlanPhase phase = ArmyPlanPhase.Editing, ArmyTransfer[] transfers = null)
    {
        plans.TryGetValue(army.LeaderId, out var previous);
        claims ??= Array.Empty<ArmyClaim>();
        // Displacement is permanent, including if the leader leaves before echoing the replacement.
        foreach (var slot in accepted.Formations ?? Array.Empty<ArmyFormation>())
            if (slot.Captain != Guid.Empty && claims.Any(c => c.Captain && c.Slot == slot.Slot))
                slot.Captain = Guid.Empty;
        var plan = new NetworkArmyPlan(accepted, session.HostEpoch, (previous?.Revision ?? 0) + 1, claims, phase,
            transfers: transfers ?? previous?.Transfers);
        if (phase == ArmyPlanPhase.Frozen)
            foreach (var id in army.Controllers)
                if (!departed.Contains(id)) awaitingApplication.Add(id);
        plans[army.LeaderId] = plan;
        if (phase == ArmyPlanPhase.Active) network.SendAll(plan);
        else
            foreach (var id in army.Controllers)
                if (!session.IsOwn(id) && !departed.Contains(id)) network.Send(id, plan);
        if (plans[army.LeaderId] == plan) Receive(plan, previous);
        if (phase == ArmyPlanPhase.Frozen) TryActivate();
    }

    private void TryActivate()
    {
        if (!session.IsLocalHost || recovering.Count != 0 || awaitingApplication.Count != 0
            || armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan) || plan.Phase == ArmyPlanPhase.Editing)) return;
        foreach (var army in armies)
        {
            var plan = plans[army.LeaderId];
            if (plan.Phase == ArmyPlanPhase.Frozen)
                Publish(army, plan.Layout, plan.Claims, ArmyPlanPhase.Active);
        }
    }

    private void Handle_Plan(MessagePayload<NetworkArmyPlan> payload) =>
        GameThread.RunSafe(() => AcceptPlan(payload.What), context: nameof(Handle_Plan));

    private void AcceptPlan(NetworkArmyPlan plan)
    {
        string leader = plan.Layout.LeaderId;
        if (disposed || plan.Layout.InstanceId != session.InstanceId || epochs.IsStale(plan.HostEpoch, session.HostEpoch)
            || !commands.ContainsKey(leader)) return;
        if (plan.HostEpoch > session.HostEpoch)
        {
            // Acknowledgments must target the server-confirmed successor, never the previous host.
            futurePlans[leader] = plan;
            return;
        }
        plans.TryGetValue(leader, out var previous);
        if (previous != null && previous.HostEpoch == plan.HostEpoch && previous.Revision >= plan.Revision) return;
        plans[leader] = plan;
        if (plan.Fallen != null)
        {
            fallen.UnionWith(plan.Fallen);
            unavailable.UnionWith(plan.Fallen);
        }
        foreach (var id in plan.Departed ?? Array.Empty<string>())
            if (!session.IsOwn(id)) Depart(session.InstanceId, id);
        Receive(plan, previous);
    }

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        var next = plan.Layout;
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            commands[next.LeaderId].Bind(plan, unavailable);
            if (previous?.Phase != ArmyPlanPhase.Active) reserves.Commit(next.Reserves);
        }
        if (Army?.LeaderId != next.LeaderId)
        {
            RefreshPermissions();
            return;
        }

        if (plan.Phase != ArmyPlanPhase.Editing)
        {
            starting = true;
            View?.LockLayout();
            dirty = false;
        }
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            // Rejoin uses catch-up batches from current simulators, not the pre-battle roster.
            waitingFor.Clear();
            pendingAgents.Clear();
        }
        if (!open) return;

        bool newHost = plan.HostEpoch != previous?.HostEpoch;
        if (IsLeader && newHost && layout != null && layout.Revision > next.Revision && plan.Phase == ArmyPlanPhase.Editing)
        {
            if (session.IsLocalHost) AcceptLayout(layout);
            else network.Send(session.HostControllerId, layout);
            return;
        }
        if (plan.Phase != ArmyPlanPhase.Active)
        {
            if (next.Revision != layout?.Revision && (!IsLeader || newHost)) Restore(plan);
            else
            {
                var claims = plan.Claims ?? Array.Empty<ArmyClaim>();
                if (IsLeader) claims = claims.Where(c => c.Generation == generations[c.Slot]).ToArray();
                View?.ApplyClaims(claims);
            }
        }
        RefreshPermissions();
        ApplyDecision(plan);
    }

    private void Restore(NetworkArmyPlan plan)
    {
        layout = plan.Layout;
        if (plan.Phase == ArmyPlanPhase.Active) return;
        ApplyLayout(plan);
        // RefreshFormation can fire class selection callbacks on a returning leader.
        foreach (var slot in layout.Formations ?? Array.Empty<ArmyFormation>())
            if (slot.Slot >= 0) generations[slot.Slot] = slot.Generation;
        dirty = false;
    }

    private void ApplyDecision(NetworkArmyPlan plan)
    {
        if (plan.Phase == ArmyPlanPhase.Editing || finished) return;
        if (plan.Phase == ArmyPlanPhase.Frozen)
        {
            Command.Apply(plan, unavailable);
            var report = new NetworkArmyReport(session.InstanceId, session.OwnControllerId, plan.HostEpoch, plan.Revision);
            if (session.IsLocalHost) AcceptReport(report);
            else network.Send(session.HostControllerId, report);
            return;
        }

        // Native completion removes mission behaviors. Never invoke it while iterating them.
        finished = true;
        open = false;
        GameThread.EnqueueSafe(() =>
        {
            if (disposed) return;
            CanFinish = true;
            if (View != null) View.Finish();
            else Mission.Current?.GetMissionBehavior<DeploymentHandler>()?.FinishDeployment();
            View = null;
            Command.RefreshOrders();
        }, context: nameof(ApplyDecision));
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
