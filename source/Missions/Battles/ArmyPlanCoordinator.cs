using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;

namespace Missions.Battles;

/// <summary>Host decisions consumed by the local deployment UI.</summary>
public interface IArmyPlanCoordinator : IDisposable
{
    bool IsActive { get; }
    bool IsLayoutLocked { get; }
    void OnHostAssigned();
    event Action<NetworkArmyPlan, NetworkArmyPlan> PlanReceived;
    event Action PermissionsChanged;
    event Action SupplyRestored;
    NetworkArmyPlan LocalPlan { get; }
    bool WaitingForArmies { get; }
    BattleArmy OutsideFallback { get; }
    bool HasLayout(BattleArmy army);
    bool HasCurrentLayout(BattleArmy army);
    bool CanTakeOver(BattleArmy army);
    void FreezeFallback(BattleArmy army);
    void RequestTransfer(int[] sources, int destination, int count);
    void Submit(NetworkArmyLayout layout);
    void Submit(NetworkArmyClaimRequest request);
    void Submit(NetworkArmyPlanApplied report);
    void Submit(NetworkInitialArmyLayout report);
    void CatchUp(string controllerId);
}

/// <summary>Orders host decisions and recovers the latest acknowledged state on succession.</summary>
public sealed class ArmyPlanCoordinator : IArmyPlanCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyPlanCoordinator>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly IHostEpochPolicy epochs;
    private readonly IArmyRoster roster;
    private readonly IArmyMembers members;
    private readonly IArmyRecovery recovery;
    private readonly IArmyCombat combat;
    private readonly HashSet<string> awaitingSnapshots = new();
    private readonly HashSet<string> awaitingApplication = new();
    private readonly Dictionary<string, NetworkArmyPlan> plans = new();
    private readonly Dictionary<string, NetworkArmyPlan> futurePlans = new();
    private readonly Dictionary<string, NetworkArmyLayout> pendingLayouts = new();
    private NetworkArmyLayout unconfirmedLayout;
    private int successionEpoch;
    private int publicationsInProgress;
    private bool disposed;

    public event Action<NetworkArmyPlan, NetworkArmyPlan> PlanReceived;
    public event Action PermissionsChanged;
    public event Action SupplyRestored;

    private bool AwaitingSnapshots => awaitingSnapshots.Count != 0;
    private bool IsPublishing => publicationsInProgress != 0;
    private BattleArmy[] Armies => members.Armies;
    public NetworkArmyPlan LocalPlan => members.Army != null && plans.TryGetValue(members.Army.LeaderId, out var plan) ? plan : null;
    public bool WaitingForArmies => Armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
        || plan.Phase != ArmyPlanPhase.Active);
    public bool IsLayoutLocked => unconfirmedLayout?.Ready == true || LocalPlan?.Phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Active;
    public bool IsActive => Armies.Length != 0 && !WaitingForArmies;

    public ArmyPlanCoordinator(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        IHostEpochPolicy epochs, IArmyMembers members, IArmyRoster roster, IArmyRecovery recovery, IArmyCombat combat)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.epochs = epochs;
        this.roster = roster;
        this.members = members;
        this.recovery = recovery;
        this.combat = combat;
        broker.Subscribe<PlayerEnteredBattle>(Handle_Entered);
    }

    public void Dispose()
    {
        disposed = true;
        broker.Unsubscribe<PlayerEnteredBattle>(Handle_Entered);
        if (Armies.Length == 0) return;
        roster.InitialSpawnsSent -= InitialSpawnsSent;
        broker.Unsubscribe<MissionPeerLeft>(Handle_Left);
        broker.Unsubscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Unsubscribe<NetworkArmyMemberAbsent>(Handle_Absent);
        broker.Unsubscribe<NetworkMissionPeerEntered>(Handle_Returned);
        broker.Unsubscribe<NetworkArmyLayout>(Handle_Layout);
        broker.Unsubscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Unsubscribe<NetworkRestoreArmySupply>(Handle_RestoreSupply);
        broker.Unsubscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Unsubscribe<NetworkArmyPlan>(Handle_Plan);
        broker.Unsubscribe<NetworkArmyPlanSnapshot>(Handle_Snapshot);
        broker.Unsubscribe<NetworkArmyPlanApplied>(Handle_Applied);
        broker.Unsubscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Unsubscribe<NetworkInitialArmyLayout>(Handle_InitialLayout);
        broker.Unsubscribe<NetworkArmyTransferRequest>(Handle_Transfer);
        broker.Unsubscribe<NetworkBattleTroopReserve>(Handle_Grant);
    }

    private void Handle_Entered(MessagePayload<PlayerEnteredBattle> payload) => Enter(payload.What.Armies);

    internal void Enter(BattleArmy[] armies)
    {
        if (disposed || Armies.Length != 0 || armies == null || armies.Length == 0) return;
        roster.Enter(armies);
        combat.Enter(armies);
        roster.InitialSpawnsSent += InitialSpawnsSent;
        broker.Subscribe<MissionPeerLeft>(Handle_Left);
        broker.Subscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Subscribe<NetworkArmyMemberAbsent>(Handle_Absent);
        broker.Subscribe<NetworkMissionPeerEntered>(Handle_Returned);
        broker.Subscribe<NetworkArmyLayout>(Handle_Layout);
        broker.Subscribe<NetworkRequestArmyPlan>(Handle_RequestPlan);
        broker.Subscribe<NetworkRestoreArmySupply>(Handle_RestoreSupply);
        broker.Subscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Subscribe<NetworkArmyPlan>(Handle_Plan);
        broker.Subscribe<NetworkArmyPlanSnapshot>(Handle_Snapshot);
        broker.Subscribe<NetworkArmyPlanApplied>(Handle_Applied);
        broker.Subscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Subscribe<NetworkInitialArmyLayout>(Handle_InitialLayout);
        broker.Subscribe<NetworkArmyTransferRequest>(Handle_Transfer);
        broker.Subscribe<NetworkBattleTroopReserve>(Handle_Grant);
    }

    public bool HasCurrentLayout(BattleArmy army) => !AwaitingSnapshots
        && plans.TryGetValue(army.LeaderId, out var plan) && plan.HostEpoch == session.HostEpoch
        && plan.Phase == ArmyPlanPhase.Editing;

    public BattleArmy OutsideFallback => Armies.FirstOrDefault(a => a != members.Army && CanTakeOver(a));
    public bool HasLayout(BattleArmy army) => plans.ContainsKey(army.LeaderId);

    public bool CanTakeOver(BattleArmy army)
    {
        if (!session.IsLocalHost || !members.IsDeparted(army.LeaderId) || AwaitingSnapshots) return false;
        if (HasLayout(army)) return HasCurrentLayout(army);

        // Only campaign-confirmed loss of the whole army permits a layout-free AI start.
        return army != members.Army && roster.InitialSent && army.Controllers.All(members.IsDisconnected);
    }

    public void FreezeFallback(BattleArmy army)
    {
        if (disposed || !CanTakeOver(army)) return;
        plans.TryGetValue(army.LeaderId, out var plan);
        Publish(army, plan?.Layout, plan?.Claims, ArmyPlanPhase.Frozen);
    }

    public void Submit(NetworkArmyLayout layout)
    {
        unconfirmedLayout = layout;
        SendToHost(layout, AcceptLayout);
    }

    public void Submit(NetworkArmyClaimRequest request) => SendToHost(request, AcceptClaim);
    public void Submit(NetworkArmyPlanApplied report) => SendToHost(report, AcceptApplied);
    public void Submit(NetworkInitialArmyLayout report) => SendToHost(report, AcceptInitial);

    public void RequestTransfer(int[] sources, int destination, int count)
    {
        if (!combat.Command.IsActive || string.IsNullOrEmpty(session.HostControllerId)) return;
        var request = new NetworkArmyTransferRequest(session.InstanceId, session.HostEpoch, session.OwnControllerId,
            sources, destination, count);
        SendToHost(request, AcceptTransfer);
    }

    private void SendToHost<T>(T request, Action<T> accept) where T : IMessage
    {
        if (disposed) return;
        if (session.IsLocalHost) accept(request);
        else network.Send(session.HostControllerId, request);
    }

    private void Handle_Layout(MessagePayload<NetworkArmyLayout> payload) =>
        GameThread.RunSafe(() => AcceptLayout(payload.What), context: nameof(Handle_Layout));

    private void AcceptLayout(NetworkArmyLayout next)
    {
        if (disposed || next.InstanceId != session.InstanceId || members.IsDeparted(next.LeaderId)) return;
        // The leader may learn the election before the host receives the server's assignment.
        if (session.HostControllerId == null || AwaitingSnapshots)
        {
            pendingLayouts[next.LeaderId] = next;
            return;
        }
        if (!session.IsLocalHost) return;
        var army = members.ArmyLedBy(next.LeaderId);
        if (army == null) return;
        plans.TryGetValue(next.LeaderId, out var current);
        if (current != null && current.Phase != ArmyPlanPhase.Editing) return;
        if (next.Revision <= (current?.Layout?.Revision ?? 0)) return;

        var claims = current?.Claims ?? Array.Empty<ArmyClaim>();
        Publish(army, next, claims.Where(c => MatchesSlot(next, c)).ToArray(),
            next.Ready ? ArmyPlanPhase.Frozen : ArmyPlanPhase.Editing);
    }

    private void Handle_Claim(MessagePayload<NetworkArmyClaimRequest> payload) =>
        GameThread.RunSafe(() => AcceptClaim(payload.What), context: nameof(Handle_Claim));

    private void AcceptClaim(NetworkArmyClaimRequest request)
    {
        if (!IsCurrentHost(request.InstanceId, request.HostEpoch)) return;
        if (!plans.TryGetValue(request.LeaderId, out var current)) return;
        var army = members.ArmyLedBy(request.LeaderId);
        var claim = request.Claim;
        string rejected = null;
        if (!HasCurrentLayout(army)) rejected = "layout unavailable";
        else if (members.IsDeparted(claim.ControllerId)) rejected = "member unavailable";
        else if (claim.Slot >= 0 && !MatchesSlot(current.Layout, claim)) rejected = "slot rebuilt";
        if (rejected != null)
        {
            Logger.Debug("Ignored army claim from {Controller} for slot {Slot}: {Reason}", claim.ControllerId, claim.Slot, rejected);
            return;
        }

        Logger.Debug("[BattleSync] Accepted army claim from {Controller} for slot {Slot} (captain={Captain}, host epoch {Epoch}, plan {Revision})",
            claim.ControllerId, claim.Slot, claim.Captain, session.HostEpoch, current.Revision + 1);
        Publish(army, current.Layout, MergeClaim(current.Claims, claim));
    }

    private static ArmyTransfer[] MergeTransfers(ArmyTransfer[] previous, ArmyTransfer[] moves)
    {
        var assignments = (previous ?? Array.Empty<ArmyTransfer>()).ToDictionary(move => move.AgentId);
        foreach (var move in moves) assignments[move.AgentId] = move;
        return assignments.Values.ToArray();
    }

    internal static ArmyClaim[] MergeClaim(ArmyClaim[] current, ArmyClaim claim)
    {
        var claims = new List<ArmyClaim>(current ?? Array.Empty<ArmyClaim>());
        claims.RemoveAll(c => c.ControllerId == claim.ControllerId || (claim.Captain && c.Captain && c.Slot == claim.Slot));
        if (claim.Slot >= 0) claims.Add(claim);
        return claims.ToArray();
    }

    private static bool MatchesSlot(NetworkArmyLayout layout, ArmyClaim claim) =>
        layout.Formations?.Any(f => f.Slot == claim.Slot && f.Generation == claim.Generation
            && f.Class != DeploymentFormationClass.Unset) == true;

    private static NetworkArmyLayout WithoutDisplacedCaptains(NetworkArmyLayout layout, ArmyClaim[] claims)
    {
        if (layout?.Formations == null || claims.Length == 0) return layout;
        ArmyFormation[] copy = null;
        for (int i = 0; i < layout.Formations.Length; i++)
        {
            var slot = layout.Formations[i];
            if (slot.Captain == Guid.Empty || !claims.Any(c => c.Captain && c.Slot == slot.Slot)) continue;
            copy ??= (ArmyFormation[])layout.Formations.Clone();
            copy[i] = slot.WithoutCaptain();
        }
        if (copy == null) return layout;
        return new NetworkArmyLayout(layout.InstanceId, layout.LeaderId, layout.Revision, copy, layout.Ready, layout.Reserves);
    }

    private void Publish(BattleArmy army, NetworkArmyLayout accepted, ArmyClaim[] claims,
        ArmyPlanPhase phase = ArmyPlanPhase.Editing, ArmyTransfer[] transfers = null)
    {
        PublishBatch(() => Broadcast(army, accepted, claims, phase, transfers));
    }

    // Local and mesh acknowledgements can arrive synchronously. Finish the entire broadcast first.
    private void PublishBatch(Action broadcast)
    {
        publicationsInProgress++;
        try { broadcast(); }
        finally { publicationsInProgress--; }
        AdvanceAppliedPlans();
    }

    private static int NextRevision(NetworkArmyPlan previous) => (previous?.Revision ?? 0) + 1;

    private void Broadcast(BattleArmy army, NetworkArmyLayout accepted, ArmyClaim[] claims,
        ArmyPlanPhase phase, ArmyTransfer[] transfers = null)
    {
        plans.TryGetValue(army.LeaderId, out var previous);
        claims ??= Array.Empty<ArmyClaim>();
        accepted = WithoutDisplacedCaptains(accepted, claims);
        var plan = new NetworkArmyPlan(accepted, session.HostEpoch, NextRevision(previous), claims, phase,
            transfers: transfers ?? previous?.Transfers, instanceId: session.InstanceId, leaderId: army.LeaderId);
        if (phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Initial)
        {
            foreach (var id in army.Controllers)
                if (!members.IsDeparted(id)) awaitingApplication.Add(id);
        }
        plans[army.LeaderId] = plan;
        bool publicDecision = phase == ArmyPlanPhase.Active || accepted == null;
        if (publicDecision) network.SendAll(plan);
        else SendToMembers(army, plan);
        Receive(plan, previous);
    }

    private void SendToMembers(BattleArmy army, NetworkArmyPlan plan)
    {
        foreach (var id in army.Controllers)
            if (!session.IsOwn(id) && !members.IsDeparted(id)) network.Send(id, plan);
    }

    private void AdvanceAppliedPlans()
    {
        if (!session.IsLocalHost || AwaitingSnapshots || IsPublishing) return;
        PromoteAppliedInitialLayouts();
        ActivateWhenAllFrozenApplied();
    }

    private void PromoteAppliedInitialLayouts()
    {
        foreach (var army in Armies)
        {
            if (!plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Initial) continue;
            if (army.Controllers.Any(awaitingApplication.Contains)) continue;
            Broadcast(army, plan.Layout, plan.Claims, ArmyPlanPhase.Editing);
        }
    }

    private void ActivateWhenAllFrozenApplied()
    {
        if (awaitingApplication.Count != 0) return;
        foreach (var army in Armies)
        {
            if (!plans.TryGetValue(army.LeaderId, out var plan)) return;
            if (plan.Phase is ArmyPlanPhase.Editing or ArmyPlanPhase.Initial) return;
        }
        foreach (var army in Armies)
        {
            var plan = plans[army.LeaderId];
            if (plan.Phase == ArmyPlanPhase.Frozen)
                Broadcast(army, plan.Layout, plan.Claims, ArmyPlanPhase.Active);
        }
    }

    private void Handle_Plan(MessagePayload<NetworkArmyPlan> payload) =>
        GameThread.RunSafe(() => AcceptPlan(payload.What), context: nameof(Handle_Plan));

    private void AcceptPlan(NetworkArmyPlan plan)
    {
        string leader = plan.LeaderId;
        if (disposed || plan.InstanceId != session.InstanceId) return;
        if (epochs.IsStale(plan.HostEpoch, session.HostEpoch)) return;
        if (members.ArmyLedBy(leader) == null) return;
        if (plan.HostEpoch > session.HostEpoch)
        {
            // Acknowledgments must target the server-confirmed successor, never the previous host.
            futurePlans[leader] = plan;
            return;
        }
        plans.TryGetValue(leader, out var previous);
        if (!plan.IsNewerThan(previous)) return;
        plans[leader] = plan;
        foreach (var id in plan.Departed ?? Array.Empty<string>())
            if (!session.IsOwn(id)) AcceptDeparture(session.InstanceId, id, ArmyDeparture.Replayed);
        foreach (var id in plan.Fallen ?? Array.Empty<string>()) members.RecordFallen(id);
        Receive(plan, previous);
    }

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        if (plan.Phase == ArmyPlanPhase.Active) combat.Activate(plan);
        if (members.Army?.LeaderId == plan.LeaderId)
        {
            bool confirmed = unconfirmedLayout != null && plan.Layout != null
                && plan.Layout.Revision >= unconfirmedLayout.Revision;
            if (confirmed || plan.Phase == ArmyPlanPhase.Active) unconfirmedLayout = null;
            roster.ReceivePlan(plan);

            // A successor may replay an older edit while our last change or Ready is still in flight.
            if (plan.HostEpoch != previous?.HostEpoch && plan.Phase == ArmyPlanPhase.Editing && unconfirmedLayout != null)
            {
                Submit(unconfirmedLayout);
                return;
            }
            PlanReceived?.Invoke(plan, previous);
        }
        else PermissionsChanged?.Invoke();
    }

    private bool IsCurrentHost(string instanceId, int hostEpoch) =>
        !disposed && session.IsLocalHost && session.InstanceId == instanceId && session.HostEpoch == hostEpoch;

    private void Handle_Applied(MessagePayload<NetworkArmyPlanApplied> payload) =>
        GameThread.RunSafe(() => AcceptApplied(payload.What), context: nameof(Handle_Applied));

    private void AcceptApplied(NetworkArmyPlanApplied report)
    {
        if (!IsCurrentHost(report.InstanceId, report.HostEpoch)) return;
        var army = members.ArmyOf(report.ControllerId);
        if (army != null && plans.TryGetValue(army.LeaderId, out var current)
            && current.Revision == report.AppliedRevision && awaitingApplication.Remove(report.ControllerId))
            AdvanceAppliedPlans();
    }

    private void Handle_Absent(MessagePayload<NetworkArmyMemberAbsent> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, ArmyDeparture.Disconnected);

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, ArmyDeparture.Withdrawn);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, ArmyDeparture.Disconnected);

    private void Depart(string instanceId, string controllerId, ArmyDeparture reason) =>
        GameThread.RunSafe(() => AcceptDeparture(instanceId, controllerId, reason), context: nameof(Depart));

    internal void AcceptDeparture(string instanceId, string controllerId, ArmyDeparture reason)
    {
        if (disposed || instanceId != session.InstanceId || !roster.Depart(controllerId, reason)) return;
        awaitingApplication.Remove(controllerId);
        if (awaitingSnapshots.Remove(controllerId) && !AwaitingSnapshots) CompleteSuccession();
        foreach (var army in Armies)
            if (army.Controllers.Contains(controllerId)) RequestInitial(army);
        AdvanceAppliedPlans();
        PermissionsChanged?.Invoke();
        combat.RefreshLiveAuthority();
    }

    private void Handle_Returned(MessagePayload<NetworkMissionPeerEntered> payload) =>
        GameThread.RunSafe(() => AcceptReturn(payload.What), context: nameof(Handle_Returned));

    internal void AcceptReturn(NetworkMissionPeerEntered peer)
    {
        if (disposed || peer.InstanceId != session.InstanceId || !members.IsDeparted(peer.ControllerId)) return;
        var returningArmy = members.ArmyOf(peer.ControllerId);
        if (CanTakeOver(returningArmy) && !plans.ContainsKey(returningArmy.LeaderId))
            recovery.SendRemainingSupply(returningArmy, peer.ControllerId, combat.FieldedAgents(returningArmy));
        roster.Return(peer.ControllerId);
        RequestInitial(returningArmy);
        PermissionsChanged?.Invoke();
        combat.RefreshLiveAuthority();
    }

    private bool CanReceive(string instanceId, int hostEpoch) =>
        !disposed && members.Army != null && session.InstanceId == instanceId && !epochs.IsStale(hostEpoch, session.HostEpoch);

    private void Handle_RequestPlan(MessagePayload<NetworkRequestArmyPlan> payload)
    {
        GameThread.RunSafe(() =>
        {
            var request = payload.What;
            if (!CanReceive(request.InstanceId, request.HostEpoch)) return;
            if (unconfirmedLayout != null) network.Send(request.HostId, unconfirmedLayout);
            network.Send(request.HostId, new NetworkArmyPlanSnapshot(session.InstanceId, session.OwnControllerId,
                request.HostEpoch, LocalPlan));
        }, context: nameof(Handle_RequestPlan));
    }

    private void Handle_RestoreSupply(MessagePayload<NetworkRestoreArmySupply> payload)
    {
        GameThread.RunSafe(() =>
        {
            var supply = payload.What;
            if (!CanReceive(supply.InstanceId, supply.HostEpoch)) return;
            if (IsLayoutLocked) return;
            recovery.RestoreSupply(supply, roster.InitialSent);
            SupplyRestored?.Invoke();
        }, context: nameof(Handle_RestoreSupply));
    }

    public void CatchUp(string controllerId)
    {
        if (!session.IsLocalHost)
        {
            var layout = unconfirmedLayout ?? LocalPlan?.Layout;
            // A new host link may have missed the leader's latest edit.
            bool leaderRejoiningHost = layout != null && session.IsOwn(layout.LeaderId)
                && session.IsHostController(controllerId) && LocalPlan?.Phase != ArmyPlanPhase.Active;
            if (leaderRejoiningHost) network.Send(controllerId, layout);
            return;
        }

        // A peer still loading during succession may have missed the request. Collect its
        // last plan before sending a potentially older copy from this host.
        if (awaitingSnapshots.Contains(controllerId))
        {
            network.Send(controllerId, new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, successionEpoch));
            return;
        }
        foreach (var army in Armies)
        {
            if (plans.TryGetValue(army.LeaderId, out var plan)
                && (plan.Phase == ArmyPlanPhase.Active || army.Controllers.Contains(controllerId)))
                network.Send(controllerId, plan.WithMembership(members.Departed.ToArray(), members.Fallen.ToArray()));
            else if (army.Controllers.Contains(controllerId)) RequestInitial(army);
        }
    }

    public void OnHostAssigned()
    {
        if (disposed || Armies.Length == 0) return;
        ReplayFuturePlans();
        if (session.IsLocalHost && session.HostEpoch > 1 && successionEpoch != session.HostEpoch)
            BeginSuccession();
        else if (!AwaitingSnapshots)
        {
            ReplayPendingLayouts();
            foreach (var army in Armies) RequestInitial(army);
        }
        PermissionsChanged?.Invoke();
    }

    private void ReplayFuturePlans()
    {
        foreach (var copy in futurePlans.Values.ToArray())
        {
            if (copy.HostEpoch > session.HostEpoch) continue;
            futurePlans.Remove(copy.LeaderId);
            if (copy.HostEpoch == session.HostEpoch) AcceptPlan(copy);
        }
    }

    private void BeginSuccession()
    {
        successionEpoch = session.HostEpoch;
        awaitingSnapshots.Clear();
        awaitingApplication.Clear();
        foreach (var id in Armies.SelectMany(a => a.Controllers))
            if (!session.IsOwn(id) && !members.IsDeparted(id)) awaitingSnapshots.Add(id);
        if (!AwaitingSnapshots)
        {
            CompleteSuccession();
            return;
        }
        var request = new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, successionEpoch);
        foreach (var id in awaitingSnapshots.ToArray()) network.Send(id, request);
    }

    private void ReplayPendingLayouts()
    {
        foreach (var pending in pendingLayouts.Values)
            if (session.IsLocalHost) AcceptLayout(pending);
        pendingLayouts.Clear();
    }

    private void Handle_Snapshot(MessagePayload<NetworkArmyPlanSnapshot> payload) =>
        GameThread.RunSafe(() => AcceptSnapshot(payload.What), context: nameof(Handle_Snapshot));

    internal void AcceptSnapshot(NetworkArmyPlanSnapshot report)
    {
        if (!IsCurrentHost(report.InstanceId, report.HostEpoch) || !awaitingSnapshots.Remove(report.ControllerId)) return;
        var army = members.ArmyOf(report.ControllerId);
        plans.TryGetValue(army.LeaderId, out var current);
        var copy = report.LastPlan;
        if (copy != null && copy.IsNewerThan(current))
            plans[army.LeaderId] = copy;
        if (!AwaitingSnapshots) CompleteSuccession();
    }

    private void CompleteSuccession()
    {
        // Rebuild every army's acknowledgement set before releasing any frozen plan.
        PublishBatch(() =>
        {
            foreach (var army in Armies)
                if (plans.TryGetValue(army.LeaderId, out var copy))
                    Broadcast(army, copy.Layout, copy.Claims, copy.Phase);
        });
        ReplayPendingLayouts();
        foreach (var army in Armies) RequestInitial(army);
        PermissionsChanged?.Invoke();
        combat.RefreshLiveAuthority();
    }

    // The campaign server can regrant the absent leader's supply after the mesh announces departure.
    private void Handle_Grant(MessagePayload<NetworkBattleTroopReserve> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || payload.What.MapEventId != session.InstanceId) return;
            foreach (var army in Armies) RequestInitial(army, payload.What.Parties);
        }, context: nameof(Handle_Grant));
    }

    private void InitialSpawnsSent()
    {
        foreach (var army in Armies) RequestInitial(army);
        PermissionsChanged?.Invoke();
    }

    private void RequestInitial(BattleArmy army, PartyReserve[] grants = null)
    {
        if (!session.IsLocalHost || AwaitingSnapshots) return;
        if (!members.IsDeparted(army.LeaderId) || HasLayout(army)) return;
        if (army != members.Army && !roster.InitialSent) return;
        recovery.RequestFromSurvivor(army, grants);
    }

    private void Handle_RequestInitial(MessagePayload<NetworkRequestInitialArmyLayout> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (!disposed) recovery.RequestInitial(payload.What);
        }, context: nameof(Handle_RequestInitial));
    }

    private void Handle_InitialLayout(MessagePayload<NetworkInitialArmyLayout> payload) =>
        GameThread.RunSafe(() => AcceptInitial(payload.What), context: nameof(Handle_InitialLayout));

    private void AcceptInitial(NetworkInitialArmyLayout report)
    {
        if (!IsCurrentHost(report.InstanceId, report.HostEpoch) || AwaitingSnapshots) return;
        var army = members.ArmyLedBy(report.InitialLayout.LeaderId);
        if (army == null || HasLayout(army) || !members.IsDeparted(army.LeaderId)) return;
        if (report.ControllerId == members.FirstSurvivor(army))
            Publish(army, report.InitialLayout, null, ArmyPlanPhase.Initial);
    }

    private void Handle_Transfer(MessagePayload<NetworkArmyTransferRequest> payload) =>
        GameThread.RunSafe(() => AcceptTransfer(payload.What), context: nameof(Handle_Transfer));

    private void AcceptTransfer(NetworkArmyTransferRequest request)
    {
        if (!IsCurrentHost(request.InstanceId, request.HostEpoch) || AwaitingSnapshots) return;
        var army = members.ArmyOf(request.ControllerId);
        if (army == null || !plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Active) return;
        long revision = ArmyCommand.AuthorityRevision(session.HostEpoch, NextRevision(plan));
        var moves = combat.Transfer(army, request, revision);
        if (moves == null) return;
        Publish(army, plan.Layout, plan.Claims, ArmyPlanPhase.Active, MergeTransfers(plan.Transfers, moves));
    }
}
