using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>The private army barrier used by normal deployment and activation.</summary>
public interface IArmyDeployment
{
    BattleArmy Army { get; }
    bool WaitingForArmies { get; }
    bool IsOwnArmyAgent(Agent agent);
    void Flush(float dt);
}

/// <summary>Local actions and permission checks shared by native bindings and shortcuts.</summary>
public interface IArmyDeploymentControls : IArmyDeployment, IDisposable
{
    NetworkArmyPlan LocalPlan { get; }
    bool IsRosterReady { get; }
    bool IsLeader { get; }
    bool IsActive { get; }
    /// <summary>Whether this mission applied the frozen plan at Ready. A player rejoining a live battle never does.</summary>
    bool AppliedReadyPlan { get; }
    bool CanClaim { get; }
    bool CanEdit { get; }
    bool CanReady { get; }
    bool CanFinish { get; }
    IArmyDeploymentView View { get; }
    string PlayerController(Agent agent);
    bool CanMoveNpc(Agent hero);
    bool CanTakeCaptainSeat(bool isMainHero, Agent incumbent);
    bool CanSelectFormation(int slot);
    void Bind(IArmyDeploymentView view);
    void OpenLayout();
    void LayoutChanged();
    void LayoutReset();
    void SlotRebuilt(int slot);
    void RequestClaim(int slot, bool captain);
    void RequestReady();
}

/// <summary>Local Order of Battle state. Only the leader publishes edits, even when a different player hosts.</summary>
public sealed class ArmyDeployment : IArmyDeploymentControls
{
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IArmyRecovery recovery;
    private readonly Action finishDeployment;
    private readonly IArmyReserves reserves;
    private readonly IArmyMembers members;
    private readonly IArmyRoster roster;
    private readonly IArmyPlanCoordinator plans;
    private readonly Func<IArmyCommand> command;
    private readonly Action<Action> enqueue;
    private readonly int[] generations = new int[(int)FormationClass.NumberOfRegularFormations];
    private NetworkArmyPlan pendingInitial;
    private NetworkArmyLayout layout;
    private bool open;
    private bool dirty;
    private bool disposed;

    public BattleArmy Army => members.Army;
    public bool IsRosterReady => roster.IsReady;
    public bool WaitingForArmies => plans.WaitingForArmies;
    public NetworkArmyPlan LocalPlan => plans.LocalPlan;
    private IArmyCommand Command => command();
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsActive => LocalPlan?.Phase == ArmyPlanPhase.Active;
    public bool AppliedReadyPlan { get; private set; }
    public IArmyDeploymentView View { get; private set; }
    public bool CanEdit => IsLeader && open && !disposed && !plans.IsLayoutLocked;
    public bool CanClaim => open && !disposed && !plans.IsLayoutLocked && plans.HasCurrentLayout(Army);
    public bool CanReady => CanClaim && (IsLeader || plans.CanTakeOver(Army));
    public bool CanFinish { get; private set; }

    public ArmyDeployment(IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IAgentFormationAssigner assigner, IArmyRecovery recovery,
        IArmyMembers members, IArmyRoster roster, IArmyReserves reserves, IArmyPlanCoordinator plans,
        Func<IArmyCommand> command, Action<Action> enqueue, Action finishDeployment)
    {
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.assigner = assigner;
        this.recovery = recovery;
        this.finishDeployment = finishDeployment;
        this.reserves = reserves;
        this.members = members;
        this.roster = roster;
        this.plans = plans;
        this.command = command;
        this.enqueue = enqueue;
        plans.PlanReceived += Receive;
        plans.PermissionsChanged += RefreshPermissions;
        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        plans.SupplyRestored += LayoutChanged;
    }

    public void Dispose()
    {
        disposed = true;
        plans.PlanReceived -= Receive;
        plans.PermissionsChanged -= RefreshPermissions;
        broker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        plans.SupplyRestored -= LayoutChanged;
        View = null;
    }

    public bool IsOwnArmyAgent(Agent agent) => members.IsOwnArmyAgent(agent);

    public bool CanSelectFormation(int slot)
    {
        if (CanFinish) return Command.CanOrder(slot);
        return View == null || CanEdit;
    }

    public void Bind(IArmyDeploymentView view) => View = view;

    public void OpenLayout()
    {
        open = true;
        if (pendingInitial != null) ApplyInitial();
        else if (LocalPlan is NetworkArmyPlan plan)
        {
            Restore(plan);
            // The shared layout can't list the soldiers a returning leader has just fielded.
            dirty = IsLeader && plan.Phase == ArmyPlanPhase.Editing;
            ApplyDecision(plan);
        }
        else if (IsLeader) dirty = true;
        RefreshPermissions();
    }

    private void Handle_FormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        if (CanEdit && members.IsOwnArmyAgent(payload.What.Agent)) dirty = true;
    }

    public void LayoutChanged()
    {
        if (CanEdit) dirty = true;
    }

    public void LayoutReset()
    {
        if (!CanEdit) return;
        View?.CancelSelection();
        View?.SyncHeroes();
        for (int slot = 0; slot < generations.Length; slot++) generations[slot]++;
        dirty = true;
    }

    public void SlotRebuilt(int slot)
    {
        if (!CanEdit) return;
        View?.CancelSelection();
        generations[slot]++;
        dirty = true;
    }

    public string PlayerController(Agent agent) => members.PlayerController(Army, agent);

    public bool CanMoveNpc(Agent hero) => IsLeader && IsOwnArmyAgent(hero) && PlayerController(hero) == null;

    public bool CanTakeCaptainSeat(bool isMainHero, Agent incumbent) =>
        isMainHero ? CanClaim : CanEdit && PlayerController(incumbent) == null;

    public void Flush(float dt)
    {
        if (disposed) return;
        if (roster.CheckPuppetTimeout(dt)) return;
        if (string.IsNullOrEmpty(session.HostControllerId)) return;
        if (pendingInitial != null)
        {
            ApplyInitial();
            return;
        }
        if (LocalPlan?.Phase == ArmyPlanPhase.Recovering) return;
        if (dirty)
        {
            PublishLayout(ready: false);
            return;
        }
        if (!open || !IsRosterReady || !recovery.NeedsReplay) return;
        var initial = recovery.TryPrepareInitial(CaptureFormations);
        if (initial != null) plans.Submit(initial);
    }

    private void PublishLayout(bool ready)
    {
        PlaceLateTroops(Command.FieldedAgents());
        var slots = CaptureFormations();
        layout = new NetworkArmyLayout(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1,
            slots, ready, reserves.Split(slots));
        dirty = false;
        plans.Submit(layout);
    }

    // Native spawning uses the slot numbered like the soldier's class, whatever class the leader gave that slot.
    private void PlaceLateTroops(IEnumerable<CoopAgentInfo> candidates)
    {
        if (layout?.Formations == null) return;
        var listed = new HashSet<Guid>(layout.Formations.SelectMany(slot => slot.Agents ?? Array.Empty<Guid>()));
        var late = candidates.Where(info => !listed.Contains(info.AgentId) && PlayerController(info.Agent) == null).ToArray();
        if (late.Length == 0) return;
        var placed = Command.FieldedAgents().Except(late);
        foreach (var (agent, slot) in reserves.PlaceLate(late, placed, layout.Formations)) assigner.Assign(agent, slot);
    }

    // A player who returns mid-battle has shown nobody its new soldiers yet. Its later waves follow the same split.
    private void PlaceReturnedTroops()
    {
        if (layout?.Formations == null) return;
        // Revision 0 means no plan has moved them.
        PlaceLateTroops(Command.FieldedAgents(session.OwnControllerId).Where(info => info.AuthorityRevision == 0));
        roster.RegisterReserves();
        reserves.Commit(reserves.Split(layout.Formations));
    }

    private ArmyFormation[] CaptureFormations()
    {
        var slots = new Dictionary<int, List<Guid>>();
        foreach (var info in Command.FieldedAgents())
        {
            int slot = (int?)info.Agent.Formation?.FormationIndex ?? ArmyFormation.UnassignedSlot;
            if (slot >= generations.Length) continue;
            if (!slots.TryGetValue(slot, out var ids))
                slots.Add(slot, ids = new());
            ids.Add(info.AgentId);
        }

        if (View != null)
        {
            for (int slot = 0; slot < View.SlotCount; slot++)
                if (!slots.ContainsKey(slot)) slots.Add(slot, new List<Guid>());
        }

        var formations = new List<ArmyFormation>();
        foreach (var pair in slots)
        {
            int slot = pair.Key;
            var agents = pair.Value.ToArray();
            if (slot == ArmyFormation.UnassignedSlot)
                formations.Add(new ArmyFormation(slot, agents, DeploymentFormationClass.Unset, 0));
            else if (View == null)
                formations.Add(new ArmyFormation(slot, agents, ((FormationClass)slot).GetOrderOfBattleFormationClass(), 0));
            else formations.Add(View.Capture(slot, agents, generations[slot]));
        }
        return formations.ToArray();
    }

    public void RequestClaim(int slot, bool captain)
    {
        if (!CanClaim) return;
        var hero = Command.LocalHero();
        if (hero == null) return;
        if (dirty) PublishLayout(ready: false);
        var target = layout?.Formations?.FirstOrDefault(f => f.Slot == slot);
        if (slot != ArmyFormation.UnassignedSlot && target == null) return;

        var claim = new ArmyClaim(session.OwnControllerId, hero.AgentId, slot, target?.Generation ?? 0, captain);
        var request = new NetworkArmyClaimRequest(session.InstanceId, Army.LeaderId, session.HostEpoch, claim);
        plans.Submit(request);
    }

    public void RequestReady()
    {
        if (!CanReady) return;
        if (!IsLeader)
        {
            plans.FreezeFallback(Army);
            return;
        }

        // Take a fresh snapshot even if the final slider change and Ready ran in the same frame.
        View?.LockLayout();
        PublishLayout(ready: true);
        RefreshPermissions();
    }

    private void RefreshPermissions() => View?.RefreshPermissions();

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        if (plan.Phase == ArmyPlanPhase.Recovering)
        {
            pendingInitial = plan;
            ApplyInitial();
            return;
        }
        pendingInitial = null;
        if (plans.IsLayoutLocked)
        {
            View?.LockLayout();
            dirty = false;
        }
        if (!open) return;
        if (plan.Layout != null && plan.Phase != ArmyPlanPhase.Active)
        {
            bool newHost = plan.HostEpoch != previous?.HostEpoch;
            ApplySynchronizedLayout(plan, newHost);
        }
        RefreshPermissions();
        ApplyDecision(plan);
    }

    private void ApplySynchronizedLayout(NetworkArmyPlan plan, bool newHost)
    {
        bool useHostLayout = !IsLeader || newHost;
        if (layout == null || (useHostLayout && plan.Layout.Revision != layout.Revision))
        {
            Restore(plan);
            return;
        }

        var claims = plan.Claims ?? Array.Empty<ArmyClaim>();
        // The leader may have rebuilt a slot locally since the host accepted this plan.
        if (IsLeader) claims = claims.Where(c => c.Generation == generations[c.Slot]).ToArray();
        View?.ApplyClaims(claims);
    }

    // A host decision can overtake another survivor's private replay on a separate link.
    private void ApplyInitial()
    {
        if (!open || !IsRosterReady || pendingInitial.HostEpoch != session.HostEpoch) return;
        var plan = pendingInitial;
        pendingInitial = null;
        if (!recovery.AcceptInitialLayout(plan.Layout, Command.FieldedAgents())) return;
        Restore(plan);
        // A returning leader may have fielded troops this layout still lists as reserves. Share its own count.
        dirty = IsLeader;
        ApplyDecision(plan);
    }

    private void Restore(NetworkArmyPlan plan)
    {
        layout = plan.Layout;
        if (layout == null || plan.Phase == ArmyPlanPhase.Active) return;
        ApplyLayout(plan);
        // RefreshFormation can fire class selection callbacks on a returning leader.
        foreach (var slot in layout.Formations ?? Array.Empty<ArmyFormation>())
            if (!slot.IsUnassigned) generations[slot.Slot] = slot.Generation;
        dirty = false;
    }

    private void ApplyDecision(NetworkArmyPlan plan)
    {
        if (!open) return;
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            FinishDeployment();
            return;
        }
        if (plan.Phase == ArmyPlanPhase.Editing) return;
        if (plan.Phase == ArmyPlanPhase.Frozen && plan.Layout != null)
        {
            Command.Apply(plan);
            AppliedReadyPlan = true;
        }
        plans.Submit(new NetworkArmyPlanApplied(session.InstanceId, session.OwnControllerId, plan.HostEpoch, plan.Revision));
    }

    private void FinishDeployment()
    {
        // Native completion removes mission behaviors. Never invoke it while iterating them.
        open = false;
        enqueue(() =>
        {
            if (disposed) return;
            CanFinish = true;
            if (!roster.PreviewSent) PlaceReturnedTroops();
            if (View != null) View.Finish();
            else finishDeployment();
            View = null;
            Command.RefreshOrders();
        });
    }

    private void ApplyLayout(NetworkArmyPlan plan)
    {
        var formations = plan.Layout.Formations ?? Array.Empty<ArmyFormation>();
        var claims = plan.Claims ?? Array.Empty<ArmyClaim>();
        if (formations.Any(slot => !slot.IsUnassigned && generations[slot.Slot] != slot.Generation))
            View?.CancelSelection();
        View?.ApplySlots(formations);
        View?.ApplyClaims(claims);
        foreach (var formation in formations)
        {
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                if (!registry.TryGetAgentInfo(id, out var info) || info.Agent == null || !info.Agent.IsActive()) continue;
                // Filters can redistribute unassigned heroes. A newer host assignment always takes priority.
                if (PlayerController(info.Agent) is string player && claims.Any(c => c.ControllerId == player)) continue;
                if (formation.IsUnassigned) info.Agent.Formation = null;
                else if ((int?)info.Agent.Formation?.FormationIndex != formation.Slot) assigner.Assign(info.Agent, formation.Slot);
            }
        }

        View?.ApplyAssignmentsAndPlacement(formations);
    }
}
