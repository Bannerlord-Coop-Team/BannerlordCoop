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
    NetworkArmyPlan LocalPlan { get; }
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
    void WaitForPuppet(Guid id, string controllerId);
    void RegisterPuppet(Guid id);
    NetworkArmyRoster CreateRoster(Guid[] agents, bool recovery = false);
    bool NeedsRecoveryRoster { get; }
    bool RecoveringInitial { get; }
    bool IsDeparted(string controllerId);
    bool HasSentInitialSpawns { get; }
    void InitialSpawnsSent();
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
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyDeployment>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly ICoopMissionComponent mission;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IArmyReserves reserves;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private enum Departure { Replayed, Withdrawn, Disconnected }
    private readonly Dictionary<string, Departure> departed = new();
    private readonly HashSet<string> unavailable = new();
    private readonly HashSet<string> fallen = new();
    private readonly Dictionary<Guid, float> pendingHealth = new();
    private readonly HashSet<Guid> transferRequests = new();
    private readonly HashSet<string> recovering = new();
    private readonly HashSet<string> awaitingApplication = new();
    private readonly Dictionary<string, NetworkArmyRoster> recoveryRosters = new();
    private NetworkRequestArmyPlan initialRequest;
    private NetworkArmyPlan pendingInitial;
    private bool rosterChanged;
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
    public NetworkArmyPlan LocalPlan => Army != null && plans.TryGetValue(Army.LeaderId, out var plan) ? plan : null;
    public bool IsActive => LocalPlan?.Phase == ArmyPlanPhase.Active;
    public bool WaitingForArmies => armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
        || plan.Phase != ArmyPlanPhase.Active);

    private bool HasCurrentLayout(BattleArmy army) => recovering.Count == 0
        && plans.TryGetValue(army.LeaderId, out var plan) && plan.HostEpoch == session.HostEpoch
        && plan.Phase == ArmyPlanPhase.Editing;

    private bool CanTakeOver(BattleArmy army) => session.IsLocalHost && departed.ContainsKey(army.LeaderId)
        && (HasCurrentLayout(army) || (army != Army && recovering.Count == 0 && HasSentInitialSpawns
            && !plans.ContainsKey(army.LeaderId) && army.Controllers.All(id => departed.TryGetValue(id, out var reason) && reason == Departure.Disconnected)));
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsRosterReady => waitingFor.Count == 0 && pendingAgents.Count == 0;
    public bool HasSentInitialSpawns { get; private set; }
    public bool RecoveringInitial => Army != null && departed.ContainsKey(Army.LeaderId) && LocalPlan == null;
    public bool NeedsRecoveryRoster => RecoveringInitial && IsRosterReady && !recoveryRosters.ContainsKey(session.OwnControllerId);
    public bool IsDeparted(string controllerId) => departed.ContainsKey(controllerId);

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
    }

    public void Dispose()
    {
        disposed = true;
        broker.Unsubscribe<PlayerEnteredBattle>(Handle_Entered);
        if (armies.Length == 0) return;
        broker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Unsubscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Unsubscribe<NetworkBattleTroopReserve>(Handle_Grant);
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
        if (armies.Length == 0) return;

        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<NetworkBattleTroopReserve>(Handle_Grant);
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
        && session.IsOwn(Army.Controllers.FirstOrDefault(id => !departed.ContainsKey(id)));

    public NetworkArmyRoster CreateRoster(Guid[] agents, bool recovery = false)
    {
        var remaining = CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId)
            .SelectMany(s => s.GetArmyReserves(Army.MapEventPartyIds, recovery)).ToArray();
        var roster = new NetworkArmyRoster(session.InstanceId, session.OwnControllerId, agents, remaining,
            recovery ? Army.Controllers.Where(id => !departed.ContainsKey(id)).ToArray() : null);
        if (recovery)
        {
            recoveryRosters[session.OwnControllerId] = roster;
            rosterChanged = true;
        }
        else reserves.Register(remaining);
        return roster;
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
            if (disposed || roster.InstanceId != session.InstanceId || Army == null || departed.ContainsKey(roster.ControllerId)) return;
            if (roster.Survivors != null)
            {
                if (LocalPlan != null) return;
                recoveryRosters[roster.ControllerId] = roster;
                rosterChanged = true;
            }
            else
            {
                if (!waitingFor.Remove(roster.ControllerId)) return;
                reserves.Register(roster.Reserves);
            }
            foreach (var id in roster.Agents ?? Array.Empty<Guid>())
                if (!registry.TryGetAgentInfo(id, out _)) pendingAgents[id] = roster.ControllerId;
        }, context: nameof(Handle_Roster));
    }

    private void Handle_Absent(MessagePayload<NetworkArmyMemberAbsent> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Disconnected);

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Withdrawn);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId, Departure.Disconnected);

    private void Depart(string instanceId, string controllerId, Departure reason = Departure.Replayed)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || instanceId != session.InstanceId || !armies.Any(a => a.Controllers.Contains(controllerId))) return;
            if (departed.TryGetValue(controllerId, out var previous))
            {
                // A plan can report an absence before the server confirms the disconnect.
                if (previous == Departure.Replayed && reason == Departure.Disconnected)
                {
                    departed[controllerId] = reason;
                    RefreshPermissions();
                }
                return;
            }
            departed.Add(controllerId, reason);
            unavailable.Add(controllerId);
            awaitingApplication.Remove(controllerId);
            if (recovering.Remove(controllerId) && recovering.Count == 0) CompleteRecovery();
            waitingFor.Remove(controllerId);
            if (reason == Departure.Withdrawn)
                foreach (var id in pendingAgents.Where(p => p.Value == controllerId).Select(p => p.Key).ToArray())
                    pendingAgents.Remove(id);
            if (Army?.Controllers.Contains(controllerId) == true)
            {
                recoveryRosters.Remove(controllerId);
                recoveryRosters.Remove(session.OwnControllerId);
            }
            foreach (var army in armies)
                if (army.Controllers.Contains(controllerId)) RequestInitial(army);
            TryActivate();
            RefreshPermissions();
            RefreshLiveAuthority();
        }, context: nameof(Depart));
    }

    public void Bind(OrderOfBattleVM view)
    {
        View = new ArmyDeploymentView(view, this, registry);
    }

    public void WaitForPuppet(Guid id, string controllerId) => pendingAgents[id] = controllerId;

    public void RegisterPuppet(Guid id)
    {
        pendingAgents.Remove(id);
        rosterChanged = true;
        if (RecoveringInitial && registry.TryGetAgentInfo(id, out var info)
            && !Army.Controllers.Contains(info.OriginalOwner))
            recoveryRosters.Remove(session.OwnControllerId);
    }

    public void OpenLayout()
    {
        open = true;
        if (pendingInitial != null) ApplyInitial();
        else if (plans.TryGetValue(Army.LeaderId, out var plan))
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
            Logger.Error("Could not field army agents {Agents}", pendingAgents.Keys);
            pendingAgents.Clear();
            Mission.Current.EndMission();
            return;
        }
        if (disposed || string.IsNullOrEmpty(session.HostControllerId)) return;
        if (pendingInitial != null)
        {
            ApplyInitial();
            return;
        }
        if (LocalPlan?.Phase == ArmyPlanPhase.Initial) return;
        if (dirty)
        {
            var slots = CaptureFormations();
            layout = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1, slots, starting,
                reserves.Split(slots));
            dirty = false;
            if (session.IsLocalHost) AcceptLayout(layout);
            else network.Send(session.HostControllerId, layout);
            return;
        }
        if (!open || !rosterChanged || initialRequest?.HostEpoch != session.HostEpoch || !RecoveringInitial || !IsRosterReady) return;
        rosterChanged = false;
        var survivors = Army.Controllers.Where(id => !departed.ContainsKey(id)).ToArray();
        if (survivors.Any(id => !recoveryRosters.TryGetValue(id, out var roster) || !survivors.SequenceEqual(roster.Survivors))) return;
        var formations = CaptureFormations();
        var request = initialRequest;
        if (!reserves.PrepareInitial(Army.MapEventPartyIds, recoveryRosters.Values, request.HostGrants, formations)) return;
        initialRequest = null;
        var initial = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, 1, formations,
            reserves: reserves.Split(formations));
        var report = new NetworkArmyReport(session.InstanceId, session.OwnControllerId, request.HostEpoch, 0,
            initialLayout: initial);
        if (session.IsLocalHost) AcceptReport(report);
        else network.Send(request.HostId, report);
    }

    private IEnumerable<CoopAgentInfo> Fielded()
    {
        foreach (var controller in registry.GetControllerIds())
            foreach (var info in registry.GetAgents(controller))
            {
                var agent = info.Agent;
                if (agent == null || agent.IsMount || !agent.IsActive() || !Contains(agent)) continue;
                yield return info;
            }
    }

    private ArmyFormation[] CaptureFormations()
    {
        var slots = new Dictionary<int, List<Guid>>();
        foreach (var info in Fielded())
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

        return slots.Select(pair => pair.Key < 0 || View == null
            ? new ArmyFormation(pair.Key, pair.Value.ToArray(), ((FormationClass)pair.Key).GetOrderOfBattleFormationClass(), 0)
            : View.Capture(pair.Key, pair.Value.ToArray(), generations[pair.Key])).ToArray();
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
            {
                if (plans.TryGetValue(army.LeaderId, out var plan)
                    && (plan.Phase == ArmyPlanPhase.Active || army.Controllers.Contains(controllerId)))
                    network.Send(controllerId, new NetworkArmyPlan(plan.Layout, plan.HostEpoch, plan.Revision,
                        plan.Claims, plan.Phase, departed.Keys.ToArray(), fallen.ToArray(), plan.Transfers, plan.InstanceId, plan.LeaderId));
                else if (army.Controllers.Contains(controllerId)) RequestInitial(army);
            }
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
        plans.TryGetValue(army.LeaderId, out var plan);
        Publish(army, plan?.Layout, plan?.Claims, ArmyPlanPhase.Frozen);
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
            plans.ContainsKey(other.LeaderId)
                ? new TextObject("{=str_coop_army_start}Start the battle with the last confirmed deployment?").ToString()
                : new TextObject("{=str_coop_army_start_ai}Start the battle with the army under AI control?").ToString(),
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
            if (disposed || peer.InstanceId != session.InstanceId || !departed.ContainsKey(peer.ControllerId)) return;
            var returningArmy = armies.First(a => a.Controllers.Contains(peer.ControllerId));
            if (CanTakeOver(returningArmy) && !plans.ContainsKey(returningArmy.LeaderId))
                SendRemainingSupply(returningArmy, peer.ControllerId);
            departed.Remove(peer.ControllerId);
            if (!fallen.Contains(peer.ControllerId)) unavailable.Remove(peer.ControllerId);
            if (Army?.LeaderId == peer.ControllerId) initialRequest = null;
            if (Army?.Controllers.Contains(peer.ControllerId) == true) recoveryRosters.Remove(session.OwnControllerId);
            RequestInitial(returningArmy);
            RefreshPermissions();
            RefreshLiveAuthority();
        }, context: nameof(Handle_Returned));
    }

    // The outside host saw no private previews. Keep its actual fielded parties on the retained
    // handoff path, but let the first returning supplier field parties whose only copies disappeared.
    private void SendRemainingSupply(BattleArmy army, string controller)
    {
        var missing = new HashSet<string>(army.MapEventPartyIds);
        foreach (var id in registry.GetControllerIds())
            foreach (var info in registry.GetAgents(id))
                if (info.Agent.IsActive() && info.Agent.Origin is CoopAgentOrigin origin)
                    missing.Remove(origin.MapEventPartyId);

        var remaining = CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId)
            .SelectMany(s => s.GetArmyReserves(army.MapEventPartyIds, includeSupplied: true))
            .Select(p => new PartyReserve(p.PartyId, 0, missing.Contains(p.PartyId)
                ? p.Entries : p.Entries.Skip(p.SuppliedCount).ToArray())).ToArray();
        if (remaining.Length != 0 || missing.Count != 0)
            network.Send(controller, new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId,
                session.HostEpoch, remaining, missing.ToArray()));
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
            futurePlans.Remove(copy.LeaderId);
            if (copy.HostEpoch == session.HostEpoch) AcceptPlan(copy);
        }
        if (session.IsLocalHost && session.HostEpoch > 1 && recoveryEpoch != session.HostEpoch)
        {
            recoveryEpoch = session.HostEpoch;
            recovering.Clear();
            awaitingApplication.Clear();
            foreach (var id in armies.SelectMany(a => a.Controllers))
                if (!session.IsOwn(id) && !departed.ContainsKey(id)) recovering.Add(id);
            var request = new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, recoveryEpoch);
            if (recovering.Count == 0) CompleteRecovery();
            else foreach (var id in recovering.ToArray()) network.Send(id, request);
        }
        else if (recovering.Count == 0)
        {
            ReplayPendingLayouts();
            foreach (var army in armies) RequestInitial(army);
        }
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
            if (request.LostPreviews != null || (IsLeader && request.HostGrants != null))
            {
                if (starting || LocalPlan?.Phase is ArmyPlanPhase.Active or ArmyPlanPhase.Frozen) return;
                reserves.Register(request.HostGrants);
                foreach (var supplier in CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId))
                {
                    if (request.LostPreviews != null && !HasSentInitialSpawns)
                        supplier.RestoreLostPreviews(request.LostPreviews);
                    if (HasSentInitialSpawns) reserves.Register(supplier.GetArmyReserves(Army.MapEventPartyIds).ToArray());
                }
                if (CanEdit) dirty = true;
                return;
            }
            if (request.HostGrants != null)
            {
                initialRequest = request;
                rosterChanged = true;
                return;
            }
            plans.TryGetValue(Army.LeaderId, out var plan);
            if (IsLeader && layout != null && (plan == null || layout.Revision > plan.Layout?.Revision))
                network.Send(request.HostId, layout);
            network.Send(request.HostId, new NetworkArmyReport(session.InstanceId, session.OwnControllerId,
                request.HostEpoch, 0, plan));
        }, context: nameof(Handle_RequestPlan));
    }

    private void Handle_Report(MessagePayload<NetworkArmyReport> payload) =>
        GameThread.RunSafe(() => AcceptReport(payload.What), context: nameof(Handle_Report));

    // The campaign server can regrant the absent leader's supply after the mesh announces departure.
    private void Handle_Grant(MessagePayload<NetworkBattleTroopReserve> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || payload.What.MapEventId != session.InstanceId) return;
            foreach (var army in armies) RequestInitial(army, payload.What.Parties);
        }, context: nameof(Handle_Grant));
    }

    public void InitialSpawnsSent()
    {
        HasSentInitialSpawns = true;
        foreach (var army in armies) RequestInitial(army);
        RefreshPermissions();
    }

    private void RequestInitial(BattleArmy army, PartyReserve[] grants = null)
    {
        if (!session.IsLocalHost || recovering.Count != 0 || !departed.ContainsKey(army.LeaderId)
            || plans.ContainsKey(army.LeaderId) || (army != Army && !HasSentInitialSpawns)) return;
        var survivor = army.Controllers.FirstOrDefault(id => !departed.ContainsKey(id));
        if (survivor == null) return;
        var parties = grants == null
            ? CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId)
                .SelectMany(s => s.GetArmyReserves(army.MapEventPartyIds, includeSupplied: true)).ToArray()
            : grants.Where(p => army.MapEventPartyIds.Contains(p.PartyId)).ToArray();
        // The leader's party belongs to the host on disconnect, even if its roster is empty.
        if (parties.Length == 0) return;
        var request = new NetworkRequestArmyPlan(session.InstanceId, session.OwnControllerId, session.HostEpoch, parties);
        if (session.IsOwn(survivor))
        {
            initialRequest = request;
            rosterChanged = true;
        }
        else network.Send(survivor, request);
    }

    private void AcceptReport(NetworkArmyReport report)
    {
        if (disposed || !session.IsLocalHost || report.InstanceId != session.InstanceId || report.HostEpoch != session.HostEpoch) return;
        var army = armies.FirstOrDefault(a => a.Controllers.Contains(report.ControllerId));
        if (army == null) return;
        plans.TryGetValue(army.LeaderId, out var current);
        if (report.InitialLayout != null)
        {
            if (recovering.Count == 0 && current == null && departed.ContainsKey(army.LeaderId)
                && report.ControllerId == army.Controllers.FirstOrDefault(id => !departed.ContainsKey(id)))
                Publish(army, report.InitialLayout, null, ArmyPlanPhase.Initial);
            return;
        }
        if (report.AppliedRevision != 0)
        {
            if (current?.Revision == report.AppliedRevision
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
        foreach (var army in armies) RequestInitial(army);
        RefreshPermissions();
        RefreshLiveAuthority();
    }

    private void Handle_Layout(MessagePayload<NetworkArmyDeployment> payload) =>
        GameThread.RunSafe(() => AcceptLayout(payload.What), context: nameof(Handle_Layout));

    private void AcceptLayout(NetworkArmyDeployment next)
    {
        if (disposed || next.InstanceId != session.InstanceId || departed.ContainsKey(next.LeaderId)) return;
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
        if (next.Revision <= (current?.Layout?.Revision ?? 0) || (current != null && current.Phase != ArmyPlanPhase.Editing)) return;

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
        if (departed.ContainsKey(claim.ControllerId) || !army.Controllers.Contains(claim.ControllerId)) return;
        if (claim.Slot >= 0 && !MatchesSlot(current.Layout, claim)) return;

        var claims = new List<ArmyClaim>(current.Claims ?? Array.Empty<ArmyClaim>());
        claims.RemoveAll(c => c.ControllerId == claim.ControllerId || (claim.Captain && c.Captain && c.Slot == claim.Slot));
        if (claim.Slot >= 0) claims.Add(claim);
        Logger.Debug("[BattleSync] Accepted army claim from {Controller} for slot {Slot} (captain={Captain}, host epoch {Epoch}, plan {Revision})",
            claim.ControllerId, claim.Slot, claim.Captain, session.HostEpoch, current.Revision + 1);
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
        foreach (var slot in accepted?.Formations ?? Array.Empty<ArmyFormation>())
            if (slot.Captain != Guid.Empty && claims.Any(c => c.Captain && c.Slot == slot.Slot))
                slot.Captain = Guid.Empty;
        var plan = new NetworkArmyPlan(accepted, session.HostEpoch, (previous?.Revision ?? 0) + 1, claims, phase,
            transfers: transfers ?? previous?.Transfers, instanceId: session.InstanceId, leaderId: army.LeaderId);
        if (phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Initial)
            foreach (var id in army.Controllers)
                if (!departed.ContainsKey(id)) awaitingApplication.Add(id);
        plans[army.LeaderId] = plan;
        if (phase == ArmyPlanPhase.Active || accepted == null) network.SendAll(plan);
        else
            foreach (var id in army.Controllers)
                if (!session.IsOwn(id) && !departed.ContainsKey(id)) network.Send(id, plan);
        if (plans[army.LeaderId] == plan) Receive(plan, previous);
        if (phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Initial) TryActivate();
    }

    private void TryActivate()
    {
        if (!session.IsLocalHost || recovering.Count != 0) return;
        foreach (var army in armies)
            if (plans.TryGetValue(army.LeaderId, out var initial) && initial.Phase == ArmyPlanPhase.Initial
                && !army.Controllers.Any(awaitingApplication.Contains))
                Publish(army, initial.Layout, initial.Claims);
        if (awaitingApplication.Count != 0 || armies.Any(a => !plans.TryGetValue(a.LeaderId, out var plan)
            || plan.Phase is ArmyPlanPhase.Editing or ArmyPlanPhase.Initial)) return;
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
            commands[plan.LeaderId].Bind(plan, unavailable);
            if (previous?.Phase != ArmyPlanPhase.Active) reserves.Commit(next?.Reserves);
        }
        if (Army?.LeaderId != plan.LeaderId)
        {
            RefreshPermissions();
            return;
        }

        initialRequest = null;
        recoveryRosters.Clear();
        pendingInitial = null;
        if (plan.Phase == ArmyPlanPhase.Initial)
        {
            pendingInitial = plan;
            rosterChanged = true;
            foreach (var slot in next.Formations ?? Array.Empty<ArmyFormation>())
                foreach (var id in slot.Agents ?? Array.Empty<Guid>())
                    if (!registry.TryGetAgentInfo(id, out _)) pendingAgents[id] = next.LeaderId;
            ApplyInitial();
            return;
        }
        if (plan.Phase is ArmyPlanPhase.Frozen or ArmyPlanPhase.Active)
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
        if (next == null)
        {
            ApplyDecision(plan);
            return;
        }

        bool newHost = plan.HostEpoch != previous?.HostEpoch;
        if (IsLeader && newHost && layout != null && layout.Revision > next.Revision && plan.Phase == ArmyPlanPhase.Editing)
        {
            if (session.IsLocalHost) AcceptLayout(layout);
            else network.Send(session.HostControllerId, layout);
            return;
        }
        if (plan.Phase != ArmyPlanPhase.Active)
        {
            if (layout == null || (next.Revision != layout.Revision && (!IsLeader || newHost))) Restore(plan);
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
        if (!open || !IsRosterReady || !rosterChanged || pendingInitial.HostEpoch != session.HostEpoch) return;
        rosterChanged = false;
        var plan = pendingInitial;
        var expected = new HashSet<Guid>((plan.Layout.Formations ?? Array.Empty<ArmyFormation>())
            .SelectMany(f => f.Agents ?? Array.Empty<Guid>()));
        // A returning leader may have just fielded troops that the survivors counted in reserves.
        // Only accept those additional agents once, against their original party and seed.
        var unfielded = new HashSet<(string Party, int Seed)>();
        if (!departed.ContainsKey(Army.LeaderId))
            foreach (var party in plan.Layout.Reserves ?? Array.Empty<ArmyReserveSlots>())
                foreach (var seed in party.Seeds) unfielded.Add((party.PartyId, seed));
        foreach (var info in Fielded())
        {
            if (expected.Remove(info.AgentId)) continue;
            var origin = (CoopAgentOrigin)info.Agent.Origin;
            if (unfielded.Remove((origin.MapEventPartyId, origin.UniqueSeed))) continue;
            Logger.Error("Unexpected fielded agent {Agent} in initial army deployment", info.AgentId);
            return;
        }
        if (expected.Count != 0) return;
        pendingInitial = null;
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
        if (plan.Phase == ArmyPlanPhase.Editing || finished) return;
        if (plan.Phase is ArmyPlanPhase.Initial or ArmyPlanPhase.Frozen)
        {
            if (plan.Phase == ArmyPlanPhase.Frozen && plan.Layout != null) Command.Apply(plan, unavailable);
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
