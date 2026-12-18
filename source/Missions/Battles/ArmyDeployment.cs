using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>The private army barrier used by normal deployment, activation and join replay.</summary>
public interface IArmyDeployment
{
    BattleArmy Army { get; }
    bool WaitingForArmies { get; }
    bool IsOwnArmyAgent(Agent agent);
    void CatchUp(string controllerId);
    void Flush(float dt);
}

/// <summary>Local actions and permission checks shared by native bindings and shortcuts.</summary>
public interface IArmyDeploymentControls : IArmyDeployment, IDisposable
{
    NetworkArmyPlan LocalPlan { get; }
    bool IsRosterReady { get; }
    bool IsLeader { get; }
    bool IsActive { get; }
    bool CanClaim { get; }
    bool CanEdit { get; }
    bool CanReady { get; }
    bool CanFinish { get; }
    bool HasView { get; }
    void UpdateHeroTargets();
    void ReleaseHeroes();
    bool IsPlayerHero(Agent agent);
    bool CanSelectFormation(int slot);
    int Generation(int slot);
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
    private readonly Func<ArmyFormation[]> capture;
    private readonly Action finishDeployment;
    private readonly IArmyReserves reserves;
    private readonly IArmyReadyInquiry inquiry;
    private readonly IArmyRoster roster;
    private readonly IArmyPlanCoordinator plans;
    private readonly Func<IArmyCommand> command;
    private readonly Action<Action> enqueue;
    private readonly int[] generations = new int[(int)FormationClass.NumberOfRegularFormations];
    private NetworkArmyPlan pendingInitial;
    private NetworkArmyLayout layout;
    private bool open;
    private bool dirty;
    private bool readyRequested;
    private bool disposed;

    public BattleArmy Army => roster.Members.Army;
    public bool IsRosterReady => roster.IsReady;
    public bool WaitingForArmies => plans.WaitingForArmies;
    public NetworkArmyPlan LocalPlan => plans.LocalPlan;
    private IArmyCommand Command => command();
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsActive => LocalPlan?.Phase == ArmyPlanPhase.Active;
    private IArmyDeploymentView View { get; set; }
    public bool HasView => View != null;
    public void UpdateHeroTargets() => View?.UpdateHeroTargets();
    public void ReleaseHeroes() => View?.ReleaseHeroes();
    private bool Locked => readyRequested || LocalPlan?.Phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Active;
    public bool CanEdit => IsLeader && open && !disposed && !Locked;
    public bool CanClaim => open && !disposed && !Locked && plans.HasCurrentLayout(Army);
    public bool CanReady => CanClaim && (IsLeader || plans.CanTakeOver(Army));
    public bool CanFinish { get; private set; }

    public ArmyDeployment(IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IAgentFormationAssigner assigner, IArmyRecovery recovery,
        IArmyRoster roster, IArmyReserves reserves, IArmyPlanCoordinator plans, IArmyReadyInquiry inquiry,
        Func<IArmyCommand> command, Action<Action> enqueue, Action finishDeployment)
    {
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.assigner = assigner;
        this.recovery = recovery;
        capture = CaptureFormations;
        this.finishDeployment = finishDeployment;
        this.reserves = reserves;
        this.roster = roster;
        this.plans = plans;
        this.inquiry = inquiry;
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
        inquiry.Dispose();
        View = null;
    }

    public bool IsOwnArmyAgent(Agent agent) => roster.Members.IsOwnArmyAgent(agent);

    public bool CanSelectFormation(int slot)
    {
        if (CanFinish) return Command.CanOrder(slot);
        return View == null || CanEdit;
    }

    public int Generation(int slot) => generations[slot];

    public void Bind(IArmyDeploymentView view) => View = view;

    public void OpenLayout()
    {
        open = true;
        if (pendingInitial != null) ApplyInitial();
        else if (LocalPlan is NetworkArmyPlan plan)
        {
            Restore(plan);
            ApplyDecision(plan);
        }
        else if (IsLeader) dirty = true;
        RefreshPermissions();
    }

    private void Handle_FormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        if (CanEdit && roster.Members.IsOwnArmyAgent(payload.What.Agent)) dirty = true;
    }

    public void LayoutChanged()
    {
        if (CanEdit) dirty = true;
    }

    public void LayoutReset()
    {
        if (!CanEdit) return;
        View?.CancelSelection();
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

    public bool IsPlayerHero(Agent agent) => Command?.IsPlayerHero(agent) == true;

    public void Flush(float dt)
    {
        if (disposed || roster.CheckPuppetTimeout(dt) || string.IsNullOrEmpty(session.HostControllerId)) return;
        if (pendingInitial != null) ApplyInitial();
        else if (LocalPlan?.Phase != ArmyPlanPhase.Initial)
        {
            if (dirty) PublishLayout();
            else if (open && IsRosterReady && recovery.NeedsReplay)
            {
                var initial = recovery.TryPrepareInitial(capture);
                if (initial != null) plans.Submit(initial);
            }
        }
    }

    private void PublishLayout()
    {
        var slots = CaptureFormations();
        layout = new NetworkArmyLayout(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1,
            slots, readyRequested, reserves.Split(slots));
        dirty = false;
        plans.Submit(layout);
    }

    private ArmyFormation[] CaptureFormations()
    {
        var slots = new Dictionary<int, List<Guid>>();
        foreach (var info in Command.FieldedAgents())
        {
            int slot = (int?)info.Agent.Formation?.FormationIndex ?? -1;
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
            if (slot < 0 || View == null)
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
        if (dirty) PublishLayout();
        var target = layout?.Formations?.FirstOrDefault(f => f.Slot == slot);
        if (slot >= 0 && target == null) return;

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
        readyRequested = true;
        View?.LockLayout();
        PublishLayout();
        RefreshPermissions();
    }

    private void RefreshPermissions()
    {
        View?.RefreshPermissions();
        var outside = plans.OutsideFallback;
        inquiry.Refresh(outside, outside != null && plans.HasLayout(outside), plans.FreezeFallback);
    }

    public void CatchUp(string controllerId) => plans.CatchUp(controllerId);

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        if (plan.Phase == ArmyPlanPhase.Initial)
        {
            pendingInitial = plan;
            ApplyInitial();
            return;
        }
        pendingInitial = null;
        if (Locked)
        {
            View?.LockLayout();
            dirty = false;
        }
        if (!open) return;
        if (plan.Layout != null && plan.Phase != ArmyPlanPhase.Active)
        {
            bool newHost = plan.HostEpoch != previous?.HostEpoch;
            if (newHost && ResendLeaderLayout(plan)) return;
            ApplySynchronizedLayout(plan, newHost);
        }
        RefreshPermissions();
        ApplyDecision(plan);
    }

    private bool ResendLeaderLayout(NetworkArmyPlan plan)
    {
        if (!IsLeader || plan.Phase != ArmyPlanPhase.Editing || layout == null) return false;
        if (layout.Revision <= plan.Layout.Revision) return false;
        plans.Submit(layout);
        return true;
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
            if (slot.Slot >= 0) generations[slot.Slot] = slot.Generation;
        dirty = false;
    }

    private void ApplyDecision(NetworkArmyPlan plan)
    {
        if (!open) return;
        switch (plan.Phase)
        {
            case ArmyPlanPhase.Frozen:
                if (plan.Layout != null) Command.Apply(plan);
                goto case ArmyPlanPhase.Initial;
            case ArmyPlanPhase.Initial:
                plans.Submit(new NetworkArmyPlanApplied(session.InstanceId, session.OwnControllerId, plan.HostEpoch, plan.Revision));
                break;
            case ArmyPlanPhase.Active:
                FinishDeployment();
                break;
        }
    }

    private void FinishDeployment()
    {
        // Native completion removes mission behaviors. Never invoke it while iterating them.
        open = false;
        enqueue(() =>
        {
            if (disposed) return;
            CanFinish = true;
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
