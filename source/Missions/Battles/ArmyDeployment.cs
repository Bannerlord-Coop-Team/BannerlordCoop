using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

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

/// <summary>Local Order of Battle state. Only the leader publishes edits, even when a different player hosts.</summary>
public sealed class ArmyDeployment : IArmyDeployment, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyDeployment>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IHostEpochPolicy epochs;
    private readonly IArmyReserves reserves;
    private readonly IArmyReadyInquiry inquiry;
    private readonly ArmyRoster roster;
    private readonly IArmyPlanCoordinator plans;
    private readonly Func<ArmyFormation[]> captureFormations;
    private readonly int[] generations = new int[(int)FormationClass.NumberOfRegularFormations];
    private NetworkArmyPlan pendingInitial;
    private NetworkArmyDeployment layout;
    private bool open;
    private bool dirty;
    private bool readyRequested;
    private bool disposed;

    public BattleArmy Army => roster.Army;
    public bool IsRosterReady => roster.IsReady;
    public bool WaitingForArmies => plans.WaitingForArmies;
    public NetworkArmyPlan LocalPlan => plans.LocalPlan;
    private IArmyCommand Command => plans.Command;
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsActive => LocalPlan?.Phase == ArmyPlanPhase.Active;
    public IArmyDeploymentView View { get; private set; }
    private bool Locked => readyRequested || LocalPlan?.Phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Active;
    public bool CanEdit => IsLeader && open && !disposed && !Locked;
    public bool CanClaim => open && !disposed && !Locked && plans.HasCurrentLayout(Army);
    public bool CanReady => CanClaim && (IsLeader || plans.CanTakeOver(Army));
    public bool CanFinish { get; private set; }

    public ArmyDeployment(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IAgentFormationAssigner assigner, IHostEpochPolicy epochs,
        ArmyRoster roster, IArmyReserves reserves, IArmyPlanCoordinator plans, IArmyReadyInquiry inquiry)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.assigner = assigner;
        this.epochs = epochs;
        this.reserves = reserves;
        this.roster = roster;
        this.plans = plans;
        this.inquiry = inquiry;
        captureFormations = CaptureFormations;
        plans.PlanReceived += Receive;
        plans.InitialRequested += RequestInitial;
        plans.PermissionsChanged += RefreshPermissions;
        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Subscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Subscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Subscribe<NetworkRestoreArmySupply>(Handle_RestoreSupply);
    }

    public void Dispose()
    {
        disposed = true;
        plans.PlanReceived -= Receive;
        plans.InitialRequested -= RequestInitial;
        plans.PermissionsChanged -= RefreshPermissions;
        broker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Unsubscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Unsubscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Unsubscribe<NetworkRestoreArmySupply>(Handle_RestoreSupply);
        inquiry.Dispose();
        View = null;
    }

    public bool IsOwnArmyAgent(Agent agent) => roster.IsOwnArmyAgent(agent);

    public bool CanSelectFormation(int slot) => CanFinish ? Command.CanOrder(slot) : View == null || CanEdit;

    public int Generation(int slot) => generations[slot];

    public void Bind(OrderOfBattleVM view)
    {
        View = new ArmyDeploymentView(view, this, registry);
    }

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
        if (CanEdit && roster.IsOwnArmyAgent(payload.What.Agent)) dirty = true;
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
        if (disposed || roster.CheckPuppetTimeout(dt) || string.IsNullOrEmpty(session.HostControllerId)) return;
        if (pendingInitial != null) ApplyInitial();
        else if (LocalPlan?.Phase != ArmyPlanPhase.Initial)
        {
            if (dirty) PublishLayout();
            else TrySendRecoveryLayout();
        }
    }

    private void PublishLayout()
    {
        var slots = CaptureFormations();
        layout = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1,
            slots, readyRequested, reserves.Split(slots));
        dirty = false;
        if (session.IsLocalHost) plans.AcceptLayout(layout);
        else network.Send(session.HostControllerId, layout);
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
        if (!CanClaim || !registry.TryGetHeroAgentInfo(Hero.MainHero, out var hero)) return;
        if (dirty) PublishLayout();
        var target = layout?.Formations?.FirstOrDefault(f => f.Slot == slot);
        if (slot >= 0 && target == null) return;

        var claim = new ArmyClaim(session.OwnControllerId, hero.AgentId, slot, target?.Generation ?? 0, captain);
        var request = new NetworkArmyClaimRequest(session.InstanceId, Army.LeaderId, session.HostEpoch, claim);
        if (session.IsLocalHost) plans.AcceptClaim(request);
        else network.Send(session.HostControllerId, request);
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

    public void CatchUp(string controllerId)
    {
        if (session.IsLocalHost) plans.CatchUp(controllerId);
        else if (IsLeader && !IsActive && layout != null && session.IsHostController(controllerId))
            network.Send(controllerId, layout);
    }

    private bool CanReceive(string instanceId, int hostEpoch) =>
        !disposed && Army != null && session.InstanceId == instanceId && !epochs.IsStale(hostEpoch, session.HostEpoch);

    private void Handle_RequestPlan(MessagePayload<NetworkRequestArmyPlan> payload)
    {
        GameThread.RunSafe(() =>
        {
            var request = payload.What;
            if (!CanReceive(request.InstanceId, request.HostEpoch)) return;
            var plan = LocalPlan;
            if (IsLeader && layout != null && (plan == null || layout.Revision > plan.Layout?.Revision))
                network.Send(request.HostId, layout);
            network.Send(request.HostId, new NetworkArmyPlanSnapshot(session.InstanceId, session.OwnControllerId,
                request.HostEpoch, plan));
        }, context: nameof(Handle_RequestPlan));
    }

    private void Handle_RestoreSupply(MessagePayload<NetworkRestoreArmySupply> payload)
    {
        GameThread.RunSafe(() =>
        {
            var supply = payload.What;
            if (Locked || !CanReceive(supply.InstanceId, supply.HostEpoch)) return;
            roster.RestoreSupply(supply);
            if (CanEdit) dirty = true;
        }, context: nameof(Handle_RestoreSupply));
    }

    private void Handle_RequestInitial(MessagePayload<NetworkRequestInitialArmyLayout> payload) =>
        GameThread.RunSafe(() => RequestInitial(payload.What), context: nameof(Handle_RequestInitial));

    private void RequestInitial(NetworkRequestInitialArmyLayout request)
    {
        if (!CanReceive(request.InstanceId, request.HostEpoch)) return;
        roster.RequestInitial(request);
    }

    private void TrySendRecoveryLayout()
    {
        if (!open || !roster.TryPrepareInitial(captureFormations, out var request, out var formations)) return;
        var initial = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, 1, formations,
            reserves: reserves.Split(formations));
        var report = new NetworkInitialArmyLayout(session.InstanceId, session.OwnControllerId, request.HostEpoch, initial);
        if (session.IsLocalHost) plans.AcceptInitial(report);
        else network.Send(request.HostId, report);
    }

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        roster.ReceivePlan(plan);
        pendingInitial = null;
        if (plan.Phase == ArmyPlanPhase.Initial)
        {
            pendingInitial = plan;
            ApplyInitial();
            return;
        }
        if (Locked)
        {
            View?.LockLayout();
            dirty = false;
        }
        if (!open) return;
        var next = plan.Layout;
        if (next == null)
        {
            ApplyDecision(plan);
            return;
        }

        bool newHost = plan.HostEpoch != previous?.HostEpoch;
        bool leaderHasNewerLayout = IsLeader && newHost && layout != null && layout.Revision > next.Revision;
        if (leaderHasNewerLayout && plan.Phase == ArmyPlanPhase.Editing)
        {
            if (session.IsLocalHost) plans.AcceptLayout(layout);
            else network.Send(session.HostControllerId, layout);
            return;
        }
        if (plan.Phase != ArmyPlanPhase.Active)
        {
            bool mustRestore = layout == null || (next.Revision != layout.Revision && (!IsLeader || newHost));
            if (mustRestore) Restore(plan);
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

    // A host decision can overtake another survivor's private replay on a separate link.
    private void ApplyInitial()
    {
        if (!open || !IsRosterReady || pendingInitial.HostEpoch != session.HostEpoch) return;
        var plan = pendingInitial;
        var ids = (plan.Layout.Formations ?? Array.Empty<ArmyFormation>()).SelectMany(f => f.Agents ?? Array.Empty<Guid>()).ToArray();
        var expected = new HashSet<Guid>(ids);
        if (ids.Length != expected.Count)
        {
            FailInitial("duplicate agents", ids);
            return;
        }
        // A returning leader may have just fielded troops that the survivors counted in reserves.
        // Only accept those additional agents once, against their original party and seed.
        var unfielded = new HashSet<(string Party, int Seed)>();
        if (!roster.IsDeparted(Army.LeaderId))
            foreach (var party in plan.Layout.Reserves ?? Array.Empty<ArmyReserveSlots>())
                foreach (var seed in party.Seeds) unfielded.Add((party.PartyId, seed));
        foreach (var info in Command.FieldedAgents())
        {
            if (expected.Remove(info.AgentId)) continue;
            var origin = (CoopAgentOrigin)info.Agent.Origin;
            if (unfielded.Remove((origin.MapEventPartyId, origin.UniqueSeed))) continue;
            FailInitial("unexpected agents", new[] { info.AgentId });
            return;
        }
        if (expected.Count != 0)
        {
            FailInitial("inactive agents", expected);
            return;
        }
        pendingInitial = null;
        Restore(plan);
        dirty = IsLeader;
        ApplyDecision(plan);
    }

    // All owner barriers and registrations have completed, so another spawn cannot fix this snapshot.
    private void FailInitial(string reason, IEnumerable<Guid> agents)
    {
        pendingInitial = null;
        Logger.Error("Invalid initial army deployment: {Reason} {Agents}", reason, agents);
        roster.FailDeployment();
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
        if (plan.Phase == ArmyPlanPhase.Editing || !open) return;
        if (plan.Phase is ArmyPlanPhase.Initial or ArmyPlanPhase.Frozen)
        {
            if (plan.Phase == ArmyPlanPhase.Frozen && plan.Layout != null) Command.Apply(plan);
            var report = new NetworkArmyPlanApplied(session.InstanceId, session.OwnControllerId, plan.HostEpoch, plan.Revision);
            if (session.IsLocalHost) plans.AcceptApplied(report);
            else network.Send(session.HostControllerId, report);
            return;
        }

        // Native completion removes mission behaviors. Never invoke it while iterating them.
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
