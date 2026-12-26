using Common.Logging;
using GameInterface.Services.MapEvents;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

internal enum ArmyOrderOwner { None, AI, Leader, Captain }

/// <summary>Applies one army's slot assignments to living agents and their mounts.</summary>
public interface IArmyCommand
{
    bool IsActive { get; }
    CoopAgentInfo LocalHero();
    void Bind(NetworkArmyPlan plan);
    void Apply(NetworkArmyPlan plan);
    void RefreshOrders();
    ArmyTransfer[] Transfer(NetworkArmyTransferRequest request, int planRevision);
    void ApplyPending(CoopAgentInfo info);
    void RefreshAuthority();
    IEnumerable<CoopAgentInfo> FieldedAgents(string controller = null);
    string Commander(int slot);
    bool CanOrder(int slot);
    bool Assign(CoopAgentInfo info, int slot);
}

/// <summary>Applies a single army's committed commands and simulation ownership on the game thread.</summary>
public class ArmyCommand : IArmyCommand
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyCommand>();
    private readonly IBattleSession session;
    private readonly ICoopMissionComponent mission;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IArmyMembers members;
    private readonly BattleArmy army;
    private readonly Dictionary<Guid, Guid> waitingForMount = new();

    private NetworkArmyPlan plan;
    public bool IsActive => plan?.Phase == ArmyPlanPhase.Active;

    public CoopAgentInfo LocalHero() => registry.GetAgents(session.OwnControllerId)
        .FirstOrDefault(info => session.IsOwn(members.PlayerController(army, info.Agent)));

    // A returning player commands again before the host hands back their hero, so any current holder counts.
    private Agent HeroAgentOf(string controller) => registry.GetControllerIds().SelectMany(registry.GetAgents)
        .FirstOrDefault(info => members.PlayerController(army, info.Agent) == controller && info.Agent.IsActive())?.Agent;

    public ArmyCommand(IBattleSession session, ICoopMissionComponent mission, IAgentFormationAssigner assigner,
        IArmyMembers members, BattleArmy army)
    {
        this.session = session;
        this.mission = mission;
        registry = mission.AgentRegistry;
        this.assigner = assigner;
        this.members = members;
        this.army = army;
    }

    // A rejoiner learns who commands each slot, but must keep live membership from the catch-up records.
    public void Bind(NetworkArmyPlan plan)
    {
        var previous = this.plan;
        this.plan = plan;
        if (plan.Phase != ArmyPlanPhase.Active) return;
        ApplyTransfers(previous);
        // A commander can withdraw after the frozen assignments but before the commit reveals the troops.
        if (previous?.Phase != ArmyPlanPhase.Active) RefreshAuthority();
    }

    public void Apply(NetworkArmyPlan plan)
    {
        Bind(plan);
        // A departure can reach peers before or after the freeze. Fence above both orders.
        long fence = AuthorityRevision(plan.HostEpoch);
        List<Guid> missing = null;
        foreach (var formation in plan.Layout?.Formations ?? Array.Empty<ArmyFormation>())
        {
            if (formation.IsUnassigned) continue;
            long revision = AboveOrphanAdoption(fence, formation.Slot);
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                if (registry.TryGetAgentInfo(id, out var info))
                    Assign(info, formation.Slot, revision, CurrentMount(info.Agent));
                else (missing ??= new()).Add(id);
            }
        }
        if (missing != null)
            Logger.Warning("Army {Leader} plan {Revision} missing fielded agents {Missing}", army.LeaderId, plan.Revision, missing);
    }

    public string Commander(int slot)
    {
        if (plan == null || slot < 0 || slot >= (int)FormationClass.NumberOfRegularFormations) return null;
        var captain = CaptainClaim(slot);
        string controller = captain?.ControllerId ?? army.LeaderId;
        return members.IsUnavailable(controller) ? null : controller;
    }

    private ArmyClaim CaptainClaim(int slot) => plan.Claims?.FirstOrDefault(c => c.Captain && c.Slot == slot);

    public bool CanOrder(int slot) => Commander(slot) is string owner && session.IsOwn(owner);

    // Native role assignment initially gives the local general every slot. Rebuild the selection after it finishes.
    public void RefreshOrders()
    {
        var team = ApplySeats();
        team?.PlayerOrderController.SelectAllFormations();
    }

    private Team ApplySeats()
    {
        var team = Mission.Current?.PlayerTeam;
        if (team?.FormationsIncludingEmpty == null || !army.Controllers.Contains(session.OwnControllerId)) return null;
        var leader = HeroAgentOf(army.LeaderId);
        foreach (var formation in team.FormationsIncludingEmpty)
            ApplySeat(formation, leader);
        return team;
    }

    private void ApplySeat(Formation formation, Agent leader)
    {
        int slot = (int)formation.FormationIndex;
        string commander = Commander(slot);
        var claim = CaptainClaim(slot);
        var captain = ResolveCaptain(slot, claim, commander);
        formation.Captain = captain;
        var orders = OrderOwner(commander, claim != null, session.IsLocalHost, formation.CountOfUnits > 0);
        if (orders == ArmyOrderOwner.AI)
        {
            GiveAiOrders(formation);
            return;
        }
        var owner = orders switch
        {
            ArmyOrderOwner.Leader => leader,
            ArmyOrderOwner.Captain => captain,
            _ => null,
        };
        if (formation.PlayerOwner != owner) formation.PlayerOwner = owner;
    }

    internal static ArmyOrderOwner OrderOwner(string commander, bool hasPlayerCaptain, bool localHost, bool occupied)
    {
        if (commander != null) return hasPlayerCaptain ? ArmyOrderOwner.Captain : ArmyOrderOwner.Leader;
        return localHost && occupied ? ArmyOrderOwner.AI : ArmyOrderOwner.None;
    }

    private Agent ResolveCaptain(int slot, ArmyClaim claim, string commander)
    {
        // A captain who left deliberately returns with a new hero agent.
        if (claim != null) return commander == null ? null : HeroAgentOf(claim.ControllerId);
        var id = plan.Layout?.Formations?.FirstOrDefault(f => f.Slot == slot)?.Captain ?? Guid.Empty;
        if (id == Guid.Empty || !registry.TryGetAgentInfo(id, out var info)) return null;
        var agent = info.Agent;
        return agent != null && agent.IsActive() ? agent : null;
    }

    public IEnumerable<CoopAgentInfo> FieldedAgents(string controller = null)
    {
        var agents = controller == null
            ? registry.GetControllerIds().SelectMany(registry.GetAgents)
            : registry.GetAgents(controller);
        foreach (var info in agents)
            if (info.Agent is { IsMount: false } agent && agent.IsActive() && army.Contains(agent))
                yield return info;
    }

    public void RefreshAuthority()
    {
        // Transfers can change the controller collections as we go.
        foreach (var info in FieldedAgents().ToArray())
            if (info.Agent.Formation != null)
                Assign(info, (int)info.Agent.Formation.FormationIndex);
        var team = ApplySeats();
        if (team == null) return;
        var orders = team.PlayerOrderController;
        foreach (var formation in team.FormationsIncludingEmpty)
        {
            if (!CanOrder((int)formation.FormationIndex) && orders.IsFormationListening(formation))
                orders.DeselectFormation(formation);
        }
    }

    public ArmyTransfer[] Transfer(NetworkArmyTransferRequest request, int planRevision)
    {
        int[] sources = request.Sources;
        int target = request.Destination;
        string rejection = null;
        if (sources == null || sources.Length == 0) rejection = "no source";
        else if (target < 0 || target >= (int)FormationClass.NumberOfRegularFormations || sources.Contains(target))
            rejection = "invalid destination";
        else if (sources.Any(slot => Commander(slot) != request.ControllerId)) rejection = "source command changed";
        if (rejection != null)
        {
            Logger.Debug("Skipping army transfer from {Controller} for plan {Revision}: {Reason}", request.ControllerId, planRevision, rejection);
            return null;
        }

        // A host outside the army has no local deployment VM or Formation.Captain for this side.
        var npcCaptains = new HashSet<Guid>((plan.Layout?.Formations ?? Array.Empty<ArmyFormation>()).Select(f => f.Captain));
        var candidates = FieldedAgents(request.ControllerId)
            .Where(info => !info.Agent.IsRunningAway && info.Agent.Formation != null
                && !npcCaptains.Contains(info.AgentId) && members.PlayerController(army, info.Agent) == null)
            .ToLookup(info => (int)info.Agent.Formation.FormationIndex);
        var counts = sources.Select(source => candidates[source].Count()).ToArray();
        var allocation = AllocateTransfer(counts, request.Count);
        if (!allocation.Any(count => count > 0))
        {
            Logger.Debug("Skipping army transfer from {Controller} for plan {Revision}: no eligible survivors", request.ControllerId, planRevision);
            return null;
        }

        long revision = AuthorityRevision(request.HostEpoch, planRevision);
        var moves = new List<ArmyTransfer>();
        for (int i = 0; i < sources.Length; i++)
        {
            foreach (var info in candidates[sources[i]].Take(allocation[i]))
            {
                var mount = CurrentMount(info.Agent);
                moves.Add(new ArmyTransfer(info.AgentId, target, revision, mount?.AgentId ?? Guid.Empty));
            }
        }
        return moves.ToArray();
    }

    // Match native proportional allocation. Assign the rounding remainder to the last nonempty source.
    internal static int[] AllocateTransfer(int[] counts, int requested)
    {
        int total = counts.Sum();
        int remaining = Math.Min(requested, total);
        var allocation = new int[counts.Length];
        for (int i = 0; i < counts.Length && remaining > 0; i++)
        {
            allocation[i] = remaining * counts[i] / total;
            remaining -= allocation[i];
            total -= counts[i];
        }
        return allocation;
    }

    private void ApplyTransfers(NetworkArmyPlan previous)
    {
        if (plan.Transfers == null) return;
        var known = previous?.HostEpoch == plan.HostEpoch ? previous.Transfers?.ToDictionary(move => move.AgentId) : null;
        foreach (var move in plan.Transfers)
        {
            if (known != null && known.TryGetValue(move.AgentId, out var old) && old.Revision == move.Revision) continue;
            if (registry.TryGetAgentInfo(move.AgentId, out var info)) ApplyTransfer(info, move);
        }
    }

    // Spawn, plan and migration messages can arrive on different links. Always use the latest decision.
    public void ApplyPending(CoopAgentInfo info)
    {
        if (plan?.Phase != ArmyPlanPhase.Active) return;
        if (waitingForMount.TryGetValue(info.AgentId, out var rider))
        {
            waitingForMount.Remove(info.AgentId);
            if (registry.TryGetAgentInfo(rider, out var registered)) ApplyPending(registered);
            return;
        }
        if (!army.Contains(info.Agent)) return;
        // The seats were refreshed before a returning commander's new hero arrived.
        if (members.PlayerController(army, info.Agent) != null) ApplySeats();
        var move = plan.Transfers?.FirstOrDefault(m => m.AgentId == info.AgentId);
        if (move != null && info.AuthorityRevision < TransferRevision(move)) ApplyTransfer(info, move);
        else if (info.Agent.Formation != null) Assign(info, (int)info.Agent.Formation.FormationIndex);
    }

    // Each new host supersedes its predecessor. Leave the low byte for adoptions between army decisions.
    internal static long AuthorityRevision(int hostEpoch, int planRevision = 0)
    {
        const int epochShift = 32;
        const int planShift = 8;
        return ((long)hostEpoch << epochShift) + ((long)planRevision << planShift);
    }

    // Recovery must supersede adoption in the old host's epoch, even for a buffered spawn.
    private long TransferRevision(ArmyTransfer move) => Math.Max(AuthorityRevision(plan.HostEpoch), move.Revision);

    // Host adoption of an orphan follows the decision and must beat its previous owner.
    private long AboveOrphanAdoption(long decision, int slot) => Commander(slot) == null ? decision + 1 : decision;

    private void ApplyTransfer(CoopAgentInfo info, ArmyTransfer move)
    {
        long revision = TransferRevision(move);
        var agent = info.Agent;
        if (info.AuthorityRevision >= revision || agent == null || !agent.IsActive()) return;
        revision = AboveOrphanAdoption(revision, move.Slot);
        bool alreadyMoved = info.AuthorityRevision >= move.Revision;
        if (alreadyMoved)
        {
            // Preserve any dismount, panic or formation clear since the original transfer.
            ReassertCurrentSlot(info, revision);
            return;
        }
        CoopAgentInfo assignedMount = null;
        if (move.MountId != Guid.Empty && !registry.TryGetAgentInfo(move.MountId, out assignedMount))
        {
            if (!registry.WasRemoved(move.MountId))
            {
                waitingForMount[move.MountId] = info.AgentId;
                return;
            }

            // The mount died while the transfer decision was in flight. The rider still moves.
            Logger.Debug("Transferring rider {AgentId} without removed mount {MountId}", info.AgentId, move.MountId);
        }
        if (Assign(info, move.Slot, revision, assignedMount) && info.Agent.IsRunningAway)
        {
            // The host selected this agent before the old owner's retreat crossed the decision.
            info.EndPanic();
        }
    }

    private void ReassertCurrentSlot(CoopAgentInfo info, long revision)
    {
        var mount = CurrentMount(info.Agent);
        if (!info.Agent.IsRunningAway && info.Agent.Formation != null)
        {
            Assign(info, (int)info.Agent.Formation.FormationIndex, revision, mount);
            return;
        }

        var mountId = mount?.CurrentAuthority == info.CurrentAuthority ? mount.AgentId : Guid.Empty;
        if (!registry.TryTransferRiderAuthority(info.CurrentAuthority, info.AgentId, revision, mountId, revision))
            Logger.Debug("Skipped superseded rider {AgentId} revision {Revision}", info.AgentId, revision);
    }

    public bool Assign(CoopAgentInfo info, int slot) =>
        Assign(info, slot, null, CurrentMount(info.Agent));

    private CoopAgentInfo CurrentMount(Agent rider) =>
        rider?.MountAgent is Agent mount && registry.TryGetAgentInfo(mount, out var info) ? info : null;

    // Local changes increment revisions only for changed owners. A host revision also overrides a pending panic.
    private bool Assign(CoopAgentInfo info, int slot, long? authorityRevision, CoopAgentInfo mount)
    {
        var agent = info.Agent;
        if (plan == null || agent == null || agent.IsMount || !agent.IsActive()) return false;
        bool hostDecided = authorityRevision.HasValue;
        if (agent.IsRunningAway && !hostDecided) return false;
        if (members.PlayerController(army, agent) is string player)
        {
            ChargeUncommandedHeroFormation(info, player);
            return false;
        }

        string commander = Commander(slot);
        string owner = commander ?? session.HostControllerId;
        if (owner == null) return false;

        bool riderChanged = info.CurrentAuthority != owner;
        bool mountChanged = mount != null && mount.CurrentAuthority != owner;
        long revision = info.AuthorityRevision;
        long mountRevision = mount?.AuthorityRevision ?? 0;
        if (hostDecided)
        {
            revision = authorityRevision.Value;
            mountRevision = authorityRevision.Value;
        }
        else
        {
            if (riderChanged) revision++;
            if (mountChanged) mountRevision++;
        }
        if (!registry.TryTransferRiderAuthority(owner, info.AgentId, revision, mount?.AgentId ?? Guid.Empty, mountRevision))
        {
            Logger.Debug("Refused transfer of {Agent} to {Owner} at rider revision {RiderRevision} and mount revision {MountRevision}",
                info.AgentId, owner, revision, mountRevision);
            return false;
        }

        bool local = session.IsOwn(owner);
        SetControl(agent, slot, local, riderChanged, mountChanged ? mount.Agent : null);
        if (IsActive && local && agent.Formation != null) SetOrders(agent.Formation, commander);
        return true;
    }

    // A remote captain's orders never reach the host simulating a disconnected player's hero.
    private void ChargeUncommandedHeroFormation(CoopAgentInfo hero, string player)
    {
        if (!IsActive || session.IsOwn(player) || !session.IsOwn(hero.CurrentAuthority)) return;
        var formation = hero.Agent.Formation;
        if (formation == null || CanOrder((int)formation.FormationIndex)) return;
        if (formation.FormationIndex >= FormationClass.NumberOfRegularFormations) PreferCharge(formation.AI);
        Charge(formation);
    }

    // Heroes start in the generals' formation, whose native behavior keeps moving them back behind the main line.
    private static void PreferCharge(FormationAI ai)
    {
        ai.ResetBehaviorWeights();
        ai.SetBehaviorWeight<BehaviorCharge>(1f);
    }

    private void SetControl(Agent agent, int slot, bool local, bool riderChanged, Agent transferredMount)
    {
        var interpolator = mission.AgentMovementHandler.Interpolator;
        if (transferredMount != null)
        {
            if (local) interpolator.Release(transferredMount);
            else interpolator.Forget(transferredMount);
        }
        if (riderChanged && !local)
        {
            interpolator.Forget(agent);
            agent.Controller = AgentControllerType.None;
            agent.SetIsAIPaused(false);
        }

        if ((int?)agent.Formation?.FormationIndex != slot) assigner.Assign(agent, slot);
        if (local && (riderChanged || agent.Controller != AgentControllerType.AI))
        {
            interpolator.Release(agent);
            agent.Controller = AgentControllerType.AI;
            if (IsActive) AgentAiWaker.Wake(agent);
            else agent.SetIsAIPaused(true);
        }
    }

    private static void SetOrders(Formation formation, string commander)
    {
        if (commander == null) GiveAiOrders(formation);
        else if (formation.IsAIControlled && formation.CountOfUnits == 1)
        {
            // On the first soldier's return, setting PlayerOwner disables the AI enabled by emptying the slot.
            formation.PlayerOwner = Mission.Current.InitialPlayerAgent;
        }
    }

    private static void GiveAiOrders(Formation formation)
    {
        if (formation.PlayerOwner != null) formation.PlayerOwner = null;
        Charge(formation);
    }

    private static void Charge(Formation formation)
    {
        if (formation.GetReadonlyMovementOrderReference().OrderEnum != MovementOrder.MovementOrderEnum.Charge)
            formation.SetMovementOrder(MovementOrder.MovementOrderCharge);
    }
}
