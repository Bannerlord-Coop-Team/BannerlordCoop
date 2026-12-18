using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.Players;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Departure = Missions.Battles.ArmyRoster.Departure;

namespace Missions.Battles;

/// <summary>Host decisions consumed by the local deployment UI.</summary>
public interface IArmyPlanCoordinator
{
    event Action<NetworkArmyPlan, NetworkArmyPlan> PlanReceived;
    event Action<NetworkRequestInitialArmyLayout> InitialRequested;
    event Action PermissionsChanged;
    IArmyCommand Command { get; }
    NetworkArmyPlan LocalPlan { get; }
    bool WaitingForArmies { get; }
    BattleArmy OutsideFallback { get; }
    bool HasLayout(BattleArmy army);
    bool HasCurrentLayout(BattleArmy army);
    bool CanTakeOver(BattleArmy army);
    void FreezeFallback(BattleArmy army);
    void AcceptLayout(NetworkArmyDeployment layout);
    void AcceptClaim(NetworkArmyClaimRequest request);
    void AcceptApplied(NetworkArmyPlanApplied report);
    void AcceptInitial(NetworkInitialArmyLayout report);
    void CatchUp(string controllerId);
}

/// <summary>Orders host decisions and recovers the latest acknowledged state on succession.</summary>
public sealed class ArmyPlanCoordinator : IArmyPlanCoordinator, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyPlanCoordinator>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly IPlayerManager players;
    private readonly IHostEpochPolicy epochs;
    private readonly ArmyRoster roster;
    private readonly IArmyReserves reserves;
    private readonly Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand;
    private readonly Dictionary<string, IArmyCommand> commands = new();
    private readonly HashSet<string> fallen = new();
    private readonly HashSet<Guid> transferRequests = new();
    private readonly HashSet<string> recovering = new();
    private readonly HashSet<string> awaitingApplication = new();
    private readonly Dictionary<string, NetworkArmyPlan> plans = new();
    private readonly Dictionary<string, NetworkArmyPlan> futurePlans = new();
    private readonly Dictionary<string, NetworkArmyDeployment> pendingLayouts = new();
    private int recoveryEpoch;
    private bool disposed;

    public event Action<NetworkArmyPlan, NetworkArmyPlan> PlanReceived;
    public event Action<NetworkRequestInitialArmyLayout> InitialRequested;
    public event Action PermissionsChanged;

    private BattleArmy[] Armies => roster.Armies;
    public IArmyCommand Command => roster.Army == null ? null : commands[roster.Army.LeaderId];
    public NetworkArmyPlan LocalPlan => roster.Army != null && plans.TryGetValue(roster.Army.LeaderId, out var plan) ? plan : null;
    public bool WaitingForArmies => Armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
        || plan.Phase != ArmyPlanPhase.Active);
    public bool IsActive => Armies.Length != 0 && !WaitingForArmies;

    public ArmyPlanCoordinator(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        IPlayerManager players, IHostEpochPolicy epochs,
        ArmyRoster roster, IArmyReserves reserves, Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.players = players;
        this.epochs = epochs;
        this.roster = roster;
        this.reserves = reserves;
        this.createCommand = createCommand;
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
        broker.Unsubscribe<NetworkArmyDeployment>(Handle_Layout);
        broker.Unsubscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Unsubscribe<NetworkArmyPlan>(Handle_Plan);
        broker.Unsubscribe<NetworkArmyPlanSnapshot>(Handle_Snapshot);
        broker.Unsubscribe<NetworkArmyPlanApplied>(Handle_Applied);
        broker.Unsubscribe<NetworkInitialArmyLayout>(Handle_InitialLayout);
        broker.Unsubscribe<NetworkArmyTransfer>(Handle_Transfer);
        broker.Unsubscribe<NetworkBattleTroopReserve>(Handle_Grant);
    }

    private void Handle_Entered(MessagePayload<PlayerEnteredBattle> payload)
    {
        if (Armies.Length != 0 || payload.What.Armies == null || payload.What.Armies.Length == 0) return;
        roster.Enter(payload.What.Armies);
        foreach (var army in Armies)
            commands.Add(army.LeaderId, createCommand(army, IsUnavailable));
        roster.InitialSpawnsSent += InitialSpawnsSent;
        broker.Subscribe<MissionPeerLeft>(Handle_Left);
        broker.Subscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Subscribe<NetworkArmyMemberAbsent>(Handle_Absent);
        broker.Subscribe<NetworkMissionPeerEntered>(Handle_Returned);
        broker.Subscribe<NetworkArmyDeployment>(Handle_Layout);
        broker.Subscribe<NetworkArmyClaimRequest>(Handle_Claim);
        broker.Subscribe<NetworkArmyPlan>(Handle_Plan);
        broker.Subscribe<NetworkArmyPlanSnapshot>(Handle_Snapshot);
        broker.Subscribe<NetworkArmyPlanApplied>(Handle_Applied);
        broker.Subscribe<NetworkInitialArmyLayout>(Handle_InitialLayout);
        broker.Subscribe<NetworkArmyTransfer>(Handle_Transfer);
        broker.Subscribe<NetworkBattleTroopReserve>(Handle_Grant);
    }

    private bool IsUnavailable(string id) => roster.IsDeparted(id) || fallen.Contains(id);

    public bool HasCurrentLayout(BattleArmy army) => recovering.Count == 0
        && plans.TryGetValue(army.LeaderId, out var plan) && plan.HostEpoch == session.HostEpoch
        && plan.Phase == ArmyPlanPhase.Editing;

    public BattleArmy OutsideFallback => Armies.FirstOrDefault(a => a != roster.Army && CanTakeOver(a));
    public bool HasLayout(BattleArmy army) => plans.ContainsKey(army.LeaderId);

    public bool CanTakeOver(BattleArmy army)
    {
        if (!session.IsLocalHost || !roster.IsDeparted(army.LeaderId) || recovering.Count != 0) return false;
        if (HasLayout(army)) return HasCurrentLayout(army);

        // Only campaign-confirmed loss of the whole army permits a layout-free AI start.
        return army != roster.Army && roster.InitialSent && army.Controllers.All(roster.IsDisconnected);
    }

    public void FreezeFallback(BattleArmy army)
    {
        if (disposed || !CanTakeOver(army)) return;
        plans.TryGetValue(army.LeaderId, out var plan);
        Publish(army, plan?.Layout, plan?.Claims, ArmyPlanPhase.Frozen);
    }

    private void Handle_Layout(MessagePayload<NetworkArmyDeployment> payload) =>
        GameThread.RunSafe(() => AcceptLayout(payload.What), context: nameof(Handle_Layout));

    public void AcceptLayout(NetworkArmyDeployment next)
    {
        if (disposed || next.InstanceId != session.InstanceId || roster.IsDeparted(next.LeaderId)) return;
        // The leader may learn the election before the host receives the server's assignment.
        if (session.HostControllerId == null || recovering.Count != 0)
        {
            pendingLayouts[next.LeaderId] = next;
            return;
        }
        if (!session.IsLocalHost) return;
        var army = Armies.FirstOrDefault(a => a.LeaderId == next.LeaderId);
        if (army == null) return;
        plans.TryGetValue(next.LeaderId, out var current);
        if (next.Revision <= (current?.Layout?.Revision ?? 0) || (current != null && current.Phase != ArmyPlanPhase.Editing)) return;

        var claims = current?.Claims ?? Array.Empty<ArmyClaim>();
        Publish(army, next, claims.Where(c => MatchesSlot(next, c)).ToArray(),
            next.Ready ? ArmyPlanPhase.Frozen : ArmyPlanPhase.Editing);
    }

    private void Handle_Claim(MessagePayload<NetworkArmyClaimRequest> payload) =>
        GameThread.RunSafe(() => AcceptClaim(payload.What), context: nameof(Handle_Claim));

    public void AcceptClaim(NetworkArmyClaimRequest request)
    {
        if (!IsCurrentHost(request.InstanceId, request.HostEpoch) || !plans.TryGetValue(request.LeaderId, out var current)) return;
        var army = Armies.First(a => a.LeaderId == request.LeaderId);
        if (!HasCurrentLayout(army)) return;
        var claim = request.Claim;
        if (roster.IsDeparted(claim.ControllerId) || !army.Controllers.Contains(claim.ControllerId)) return;
        if (claim.Slot >= 0 && !MatchesSlot(current.Layout, claim)) return;

        Logger.Debug("[BattleSync] Accepted army claim from {Controller} for slot {Slot} (captain={Captain}, host epoch {Epoch}, plan {Revision})",
            claim.ControllerId, claim.Slot, claim.Captain, session.HostEpoch, current.Revision + 1);
        Publish(army, current.Layout, MergeClaim(current.Claims, claim));
    }

    internal static ArmyClaim[] MergeClaim(ArmyClaim[] current, ArmyClaim claim)
    {
        var claims = new List<ArmyClaim>(current ?? Array.Empty<ArmyClaim>());
        claims.RemoveAll(c => c.ControllerId == claim.ControllerId || (claim.Captain && c.Captain && c.Slot == claim.Slot));
        if (claim.Slot >= 0) claims.Add(claim);
        return claims.ToArray();
    }

    private static bool MatchesSlot(NetworkArmyDeployment layout, ArmyClaim claim) =>
        layout.Formations?.Any(f => f.Slot == claim.Slot && f.Generation == claim.Generation
            && f.Class != DeploymentFormationClass.Unset) == true;

    private static NetworkArmyDeployment WithoutDisplacedCaptains(NetworkArmyDeployment layout, ArmyClaim[] claims)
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
        return new NetworkArmyDeployment(layout.InstanceId, layout.LeaderId, layout.Revision, copy, layout.Ready, layout.Reserves);
    }

    private void Publish(BattleArmy army, NetworkArmyDeployment accepted, ArmyClaim[] claims,
        ArmyPlanPhase phase = ArmyPlanPhase.Editing, ArmyTransfer[] transfers = null)
    {
        plans.TryGetValue(army.LeaderId, out var previous);
        claims ??= Array.Empty<ArmyClaim>();
        accepted = WithoutDisplacedCaptains(accepted, claims);
        var plan = new NetworkArmyPlan(accepted, session.HostEpoch, (previous?.Revision ?? 0) + 1, claims, phase,
            transfers: transfers ?? previous?.Transfers, instanceId: session.InstanceId, leaderId: army.LeaderId);
        if (phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Initial)
            foreach (var id in army.Controllers)
                if (!roster.IsDeparted(id)) awaitingApplication.Add(id);
        plans[army.LeaderId] = plan;
        if (phase == ArmyPlanPhase.Active || accepted == null) network.SendAll(plan);
        else
            foreach (var id in army.Controllers)
                if (!session.IsOwn(id) && !roster.IsDeparted(id)) network.Send(id, plan);
        // A synchronous last acknowledgement can already have advanced Initial or Frozen.
        if (plans[army.LeaderId] == plan) Receive(plan, previous);
        if (phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Initial) TryActivate();
    }

    private void TryActivate()
    {
        if (!session.IsLocalHost || recovering.Count != 0) return;
        foreach (var army in Armies)
            if (plans.TryGetValue(army.LeaderId, out var initial) && initial.Phase == ArmyPlanPhase.Initial
                && !army.Controllers.Any(awaitingApplication.Contains))
                Publish(army, initial.Layout, initial.Claims);
        if (awaitingApplication.Count != 0 || Armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
            || plan.Phase is ArmyPlanPhase.Editing or ArmyPlanPhase.Initial)) return;
        foreach (var army in Armies)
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
        string leader = plan.LeaderId;
        if (disposed || plan.InstanceId != session.InstanceId || epochs.IsStale(plan.HostEpoch, session.HostEpoch)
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
        if (plan.Fallen != null) fallen.UnionWith(plan.Fallen);
        foreach (var id in plan.Departed ?? Array.Empty<string>())
            if (!session.IsOwn(id)) Depart(session.InstanceId, id, Departure.Replayed);
        Receive(plan, previous);
    }

    private void Receive(NetworkArmyPlan plan, NetworkArmyPlan previous)
    {
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            commands[plan.LeaderId].Bind(plan);
            if (previous?.Phase != ArmyPlanPhase.Active) reserves.Commit(plan.Layout?.Reserves);
        }
        if (roster.Army?.LeaderId == plan.LeaderId) PlanReceived?.Invoke(plan, previous);
        else PermissionsChanged?.Invoke();
    }

    private bool IsCurrentHost(string instanceId, int hostEpoch) =>
        !disposed && session.IsLocalHost && session.InstanceId == instanceId && session.HostEpoch == hostEpoch;

    private void Handle_Applied(MessagePayload<NetworkArmyPlanApplied> payload) =>
        GameThread.RunSafe(() => AcceptApplied(payload.What), context: nameof(Handle_Applied));

    public void AcceptApplied(NetworkArmyPlanApplied report)
    {
        if (!IsCurrentHost(report.InstanceId, report.HostEpoch)) return;
        var army = Armies.FirstOrDefault(a => a.Controllers.Contains(report.ControllerId));
        if (army != null && plans.TryGetValue(army.LeaderId, out var current)
            && current.Revision == report.AppliedRevision && awaitingApplication.Remove(report.ControllerId))
            TryActivate();
    }

    private void Handle_Absent(MessagePayload<NetworkArmyMemberAbsent> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Disconnected);

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Withdrawn);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Disconnected);

    private void Depart(string instanceId, string controllerId, Departure reason)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || instanceId != session.InstanceId || !roster.Depart(controllerId, reason)) return;
            awaitingApplication.Remove(controllerId);
            if (recovering.Remove(controllerId) && recovering.Count == 0) CompleteRecovery();
            foreach (var army in Armies)
                if (army.Controllers.Contains(controllerId)) RequestInitial(army);
            TryActivate();
            PermissionsChanged?.Invoke();
            RefreshLiveAuthority();
        }, context: nameof(Depart));
    }

    private void Handle_Returned(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        GameThread.RunSafe(() =>
        {
            var peer = payload.What;
            if (disposed || peer.InstanceId != session.InstanceId || !roster.IsDeparted(peer.ControllerId)) return;
            var returningArmy = Armies.First(a => a.Controllers.Contains(peer.ControllerId));
            if (CanTakeOver(returningArmy) && !plans.ContainsKey(returningArmy.LeaderId))
                SendRemainingSupply(returningArmy, peer.ControllerId);
            roster.Return(peer.ControllerId);
            RequestInitial(returningArmy);
            PermissionsChanged?.Invoke();
            RefreshLiveAuthority();
        }, context: nameof(Handle_Returned));
    }

    // The outside host saw no private previews. Keep its actual fielded parties on the retained
    // handoff path, but let the first returning supplier field parties whose only copies disappeared.
    private void SendRemainingSupply(BattleArmy army, string controller)
    {
        var missing = new HashSet<string>(army.MapEventPartyIds);
        foreach (var info in commands[army.LeaderId].FieldedAgents())
            missing.Remove(((CoopAgentOrigin)info.Agent.Origin).MapEventPartyId);

        var remaining = new List<PartyReserve>();
        foreach (var party in roster.GetGrants(army, includeSupplied: true))
        {
            var entries = party.Entries ?? Array.Empty<TroopReserveEntry>();
            if (!missing.Contains(party.PartyId)) entries = entries.Skip(party.SuppliedCount).ToArray();
            remaining.Add(new PartyReserve(party.PartyId, 0, entries));
        }
        if (remaining.Count != 0 || missing.Count != 0)
            network.Send(controller, new NetworkRestoreArmySupply(session.InstanceId, session.HostEpoch,
                remaining.ToArray(), missing.ToArray()));
    }

    public void CatchUp(string controllerId)
    {
        // A peer still loading during succession may have missed the request. Collect its
        // last plan before sending a potentially older copy from this host.
        if (recovering.Contains(controllerId))
        {
            network.Send(controllerId, new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, recoveryEpoch));
            return;
        }
        foreach (var army in Armies)
        {
            if (plans.TryGetValue(army.LeaderId, out var plan)
                && (plan.Phase == ArmyPlanPhase.Active || army.Controllers.Contains(controllerId)))
                network.Send(controllerId, plan.WithMembership(roster.Departed.ToArray(), fallen.ToArray()));
            else if (army.Controllers.Contains(controllerId)) RequestInitial(army);
        }
    }

    public void OnHostAssigned()
    {
        if (disposed || Armies.Length == 0) return;
        foreach (var copy in futurePlans.Values.ToArray())
        {
            if (copy.HostEpoch > session.HostEpoch) continue;
            futurePlans.Remove(copy.LeaderId);
            if (copy.HostEpoch == session.HostEpoch) AcceptPlan(copy);
        }
        if (session.IsLocalHost && session.HostEpoch > 1 && recoveryEpoch != session.HostEpoch)
        {
            recoveryEpoch = session.HostEpoch;
            recovering.Clear();
            awaitingApplication.Clear();
            foreach (var id in Armies.SelectMany(a => a.Controllers))
                if (!session.IsOwn(id) && !roster.IsDeparted(id)) recovering.Add(id);
            var request = new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, recoveryEpoch);
            if (recovering.Count == 0) CompleteRecovery();
            else foreach (var id in recovering.ToArray()) network.Send(id, request);
        }
        else if (recovering.Count == 0)
        {
            ReplayPendingLayouts();
            foreach (var army in Armies) RequestInitial(army);
        }
        PermissionsChanged?.Invoke();
    }

    private void ReplayPendingLayouts()
    {
        foreach (var pending in pendingLayouts.Values)
            if (session.IsLocalHost) AcceptLayout(pending);
        pendingLayouts.Clear();
    }

    private void Handle_Snapshot(MessagePayload<NetworkArmyPlanSnapshot> payload)
    {
        GameThread.RunSafe(() =>
        {
            var report = payload.What;
            if (!IsCurrentHost(report.InstanceId, report.HostEpoch) || !recovering.Remove(report.ControllerId)) return;
            var army = Armies.First(a => a.Controllers.Contains(report.ControllerId));
            plans.TryGetValue(army.LeaderId, out var current);
            var copy = report.LastPlan;
            if (copy != null && (current == null || copy.HostEpoch > current.HostEpoch
                || (copy.HostEpoch == current.HostEpoch && copy.Revision > current.Revision)))
                plans[army.LeaderId] = copy;
            if (recovering.Count == 0) CompleteRecovery();
        }, context: nameof(Handle_Snapshot));
    }

    private void CompleteRecovery()
    {
        foreach (var army in Armies)
            if (plans.TryGetValue(army.LeaderId, out var copy))
                Publish(army, copy.Layout, copy.Claims, copy.Phase);
        ReplayPendingLayouts();
        foreach (var army in Armies) RequestInitial(army);
        PermissionsChanged?.Invoke();
        RefreshLiveAuthority();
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
        if (!session.IsLocalHost || recovering.Count != 0 || !roster.IsDeparted(army.LeaderId)
            || plans.ContainsKey(army.LeaderId) || (army != roster.Army && !roster.InitialSent)) return;
        var survivor = roster.FirstSurvivor(army);
        if (survivor == null) return;
        PartyReserve[] parties;
        if (grants == null) parties = roster.GetGrants(army, includeSupplied: true);
        else parties = grants.Where(p => army.MapEventPartyIds.Contains(p.PartyId)).ToArray();
        // The leader's party belongs to the host on disconnect, even if its roster is empty.
        if (parties.Length == 0) return;
        var request = new NetworkRequestInitialArmyLayout(session.InstanceId, session.OwnControllerId, session.HostEpoch, parties);
        if (session.IsOwn(survivor)) InitialRequested?.Invoke(request);
        else network.Send(survivor, request);
    }

    private void Handle_InitialLayout(MessagePayload<NetworkInitialArmyLayout> payload) =>
        GameThread.RunSafe(() => AcceptInitial(payload.What), context: nameof(Handle_InitialLayout));

    public void AcceptInitial(NetworkInitialArmyLayout report)
    {
        if (!IsCurrentHost(report.InstanceId, report.HostEpoch) || recovering.Count != 0) return;
        var army = Armies.FirstOrDefault(a => a.LeaderId == report.InitialLayout.LeaderId);
        if (army == null || HasLayout(army) || !roster.IsDeparted(army.LeaderId)) return;
        if (report.ControllerId == roster.FirstSurvivor(army))
            Publish(army, report.InitialLayout, null, ArmyPlanPhase.Initial);
    }

    public bool AssignReinforcement(CoopAgentInfo info)
    {
        if (Armies.Length == 0 || info.Agent.Origin is not CoopAgentOrigin origin) return false;
        foreach (var army in Armies)
        {
            if (!army.MapEventPartyIds.Contains(origin.MapEventPartyId)
                || !plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Active) continue;
            int slot = reserves.GetSlot(origin);
            return commands[army.LeaderId].Assign(info, slot, active: true);
        }
        return false;
    }

    public void OnFallen(Agent agent)
    {
        if (Armies.Length == 0 || agent?.Character is not CharacterObject character || !character.IsHero
            || !players.TryGetPlayer(character.HeroObject, out var player) || !fallen.Add(player.ControllerId)) return;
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

    public void RequestTransfer(int[] sources, int destination, int count)
    {
        if (disposed || LocalPlan?.Phase != ArmyPlanPhase.Active || string.IsNullOrEmpty(session.HostControllerId)) return;
        var request = new NetworkArmyTransfer(session.InstanceId, session.HostEpoch, session.OwnControllerId,
            sources, destination, count);
        if (session.IsLocalHost) AcceptTransfer(request);
        else network.Send(session.HostControllerId, request);
    }

    private void Handle_Transfer(MessagePayload<NetworkArmyTransfer> payload) =>
        GameThread.RunSafe(() => AcceptTransfer(payload.What), context: nameof(Handle_Transfer));

    private void AcceptTransfer(NetworkArmyTransfer request)
    {
        if (!IsCurrentHost(request.InstanceId, request.HostEpoch) || recovering.Count != 0
            || !transferRequests.Add(request.RequestId)) return;
        var army = Armies.FirstOrDefault(a => a.Controllers.Contains(request.ControllerId));
        if (army == null || !plans.TryGetValue(army.LeaderId, out var plan) || plan.Phase != ArmyPlanPhase.Active) return;
        var moves = commands[army.LeaderId].Transfer(request);
        if (moves != null) Publish(army, plan.Layout, plan.Claims, ArmyPlanPhase.Active, moves);
    }

    public void OnPuppetRegistered(CoopAgentInfo info)
    {
        foreach (var command in commands.Values) command.ApplyPending(info);
    }
}
