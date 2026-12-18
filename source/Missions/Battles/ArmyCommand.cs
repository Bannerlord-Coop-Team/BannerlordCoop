using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

public interface IArmyCommand
{
    void Bind(NetworkArmyPlan plan, ISet<string> unavailable);
    void Apply(NetworkArmyPlan plan, ISet<string> unavailable);
    void RefreshOrders();
    ArmyTransfer[] Transfer(NetworkArmyTransfer request);
    void ApplyPending(CoopAgentInfo info);
    void RefreshAuthority();
    string Commander(int slot);
    bool CanOrder(int slot);
    bool IsPlayerHero(Agent agent);
    bool Assign(CoopAgentInfo info, int slot, bool active);
}

/// <summary>Applies a single army's committed commands and simulation ownership on the game thread.</summary>
public class ArmyCommand : IArmyCommand
{
    private readonly IBattleSession session;
    private readonly ICoopMissionComponent mission;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly IPlayerManager players;
    private readonly BattleArmy army;
    private NetworkArmyPlan plan;
    private readonly Dictionary<Guid, Guid> waitingForMount = new();
    private ISet<string> unavailable;

    public ArmyCommand(IBattleSession session, ICoopMissionComponent mission, IAgentFormationAssigner assigner,
        IPlayerManager players, BattleArmy army)
    {
        this.session = session;
        this.mission = mission;
        registry = mission.AgentRegistry;
        this.assigner = assigner;
        this.players = players;
        this.army = army;
    }

    // A rejoiner learns who commands each slot, but must keep live membership from the catch-up records.
    public void Bind(NetworkArmyPlan plan, ISet<string> unavailable)
    {
        var previous = this.plan;
        this.plan = plan;
        this.unavailable = unavailable;
        if (plan.Phase != ArmyPlanPhase.Active) return;
        ApplyTransfers(previous);
        if (previous == null) RefreshAuthority();
    }

    public void Apply(NetworkArmyPlan plan, ISet<string> unavailable)
    {
        Bind(plan, unavailable);
        // A partial freeze and a host adoption can advance different copies by different amounts.
        // Fence recovered assignments above both paths in the new host's epoch.
        long? revision = plan.HostEpoch > 1 ? (long)plan.HostEpoch << 32 : null;
        foreach (var formation in plan.Layout?.Formations ?? Array.Empty<ArmyFormation>())
        {
            if (formation.Slot < 0) continue;
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
                if (registry.TryGetAgentInfo(id, out var info))
                    Assign(info, formation.Slot, active: false, revision, null);
        }
    }

    public string Commander(int slot)
    {
        if (plan == null || slot < 0 || slot >= 8) return null;
        var captain = plan.Claims?.FirstOrDefault(c => c.Captain && c.Slot == slot);
        string controller = captain?.ControllerId ?? army.LeaderId;
        return unavailable.Contains(controller) ? null : controller;
    }

    public bool CanOrder(int slot) => Commander(slot) is string owner && session.IsOwn(owner);

    public bool IsPlayerHero(Agent agent) => PlayerController(agent) != null;

    private string PlayerController(Agent agent) =>
        agent?.Character is CharacterObject character && character.IsHero
        && players.TryGetPlayer(character.HeroObject, out var player) && army.Controllers.Contains(player.ControllerId)
            ? player.ControllerId : null;

    // Native role assignment initially gives the local general every slot. Rebuild the selection after it finishes.
    public void RefreshOrders() => RefreshOrders(afterDeployment: true);

    private void RefreshOrders(bool afterDeployment)
    {
        var team = Mission.Current?.PlayerTeam;
        if (team?.FormationsIncludingEmpty == null || !army.Controllers.Contains(session.OwnControllerId)) return;

        var leader = registry.GetAgents(army.LeaderId).FirstOrDefault(i => PlayerController(i.Agent) == army.LeaderId)?.Agent;
        var orders = team.PlayerOrderController;
        foreach (var formation in team.FormationsIncludingEmpty)
        {
            int slot = (int)formation.FormationIndex;
            var commander = Commander(slot);
            var claim = plan.Claims?.FirstOrDefault(c => c.Captain && c.Slot == slot);
            Guid captainId = claim?.AgentId ?? plan.Layout?.Formations?.FirstOrDefault(f => f.Slot == slot)?.Captain ?? Guid.Empty;
            Agent captain = captainId != Guid.Empty && registry.TryGetAgentInfo(captainId, out var info)
                && info.Agent.IsActive() ? info.Agent : null;
            Agent owner = claim == null ? leader : captain;
            if (commander == null)
            {
                owner = null;
                if (claim != null) captain = null;
            }
            formation.Captain = captain;
            if (!afterDeployment && formation.PlayerOwner == owner) continue;
            formation.PlayerOwner = owner;
            if (!afterDeployment && !CanOrder(slot) && orders.IsFormationListening(formation))
                orders.DeselectFormation(formation);
            if (commander == null && session.IsLocalHost && formation.CountOfUnits > 0)
                formation.SetMovementOrder(MovementOrder.MovementOrderCharge);
        }
        if (afterDeployment) orders.SelectAllFormations();
    }

    public void RefreshAuthority()
    {
        // Transfers may already have emptied or refilled the original slots. Only live membership matters here.
        foreach (var info in registry.GetControllerIds().SelectMany(registry.GetAgents).ToArray())
        {
            var agent = info.Agent;
            if (agent == null || agent.IsMount || !agent.IsActive() || agent.Formation == null || agent.Origin is not CoopAgentOrigin origin
                || !army.MapEventPartyIds.Contains(origin.MapEventPartyId)) continue;
            Assign(info, (int)agent.Formation.FormationIndex, active: true);
        }
        RefreshOrders(afterDeployment: false);
    }

    public ArmyTransfer[] Transfer(NetworkArmyTransfer request)
    {
        int[] sources = request.Sources;
        int target = request.Destination;
        if (sources == null || sources.Length == 0 || target < 0 || target >= 8 || sources.Contains(target)
            || sources.Any(slot => Commander(slot) != request.ControllerId)) return null;

        // A host outside the army has no local deployment VM or Formation.Captain for this side.
        var npcCaptains = new HashSet<Guid>((plan.Layout?.Formations ?? Array.Empty<ArmyFormation>()).Select(f => f.Captain));
        var candidates = registry.GetAgents(request.ControllerId)
            .Where(info => info.Agent is { IsMount: false, IsRunningAway: false, Formation: not null } agent
                && agent.IsActive() && !npcCaptains.Contains(info.AgentId) && !IsPlayerHero(agent)
                && agent.Origin is CoopAgentOrigin origin
                && army.MapEventPartyIds.Contains(origin.MapEventPartyId)
                && sources.Contains((int)agent.Formation.FormationIndex))
            .ToLookup(info => (int)info.Agent.Formation.FormationIndex);
        int total = candidates.Sum(group => group.Count());
        int remaining = Math.Min(request.Count, total);
        if (remaining <= 0) return null;

        // Match native proportional allocation across the selected sources. Round the last source up.
        var assignments = (plan.Transfers ?? Array.Empty<ArmyTransfer>()).ToDictionary(move => move.AgentId);
        // Leave room between host decisions for disconnect adoption and rejoin on the campaign link.
        long revision = ((long)session.HostEpoch << 32) + ((long)(plan.Revision + 1) << 8);
        foreach (int source in sources)
        {
            if (remaining == 0) break;
            var group = candidates[source];
            int count = group.Count();
            int take = remaining * count / total;
            foreach (var info in group.Take(take))
            {
                registry.TryGetAgentInfo(info.Agent.MountAgent, out var mount);
                assignments[info.AgentId] = new ArmyTransfer(info.AgentId, target, revision, mount?.AgentId ?? Guid.Empty);
            }
            remaining -= take;
            total -= count;
        }
        return assignments.Values.ToArray();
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
        if (info.Agent?.Origin is not CoopAgentOrigin origin || !army.MapEventPartyIds.Contains(origin.MapEventPartyId)) return;
        var move = plan.Transfers?.FirstOrDefault(m => m.AgentId == info.AgentId);
        if (move != null && info.AuthorityRevision < TransferRevision(move)) ApplyTransfer(info, move);
        else if (info.Agent.Formation != null) Assign(info, (int)info.Agent.Formation.FormationIndex, active: true);
    }

    // Recovery must supersede adoption in the old host's epoch, even for a buffered spawn.
    private long TransferRevision(ArmyTransfer move) => Math.Max((long)plan.HostEpoch << 32, move.Revision);

    private void ApplyTransfer(CoopAgentInfo info, ArmyTransfer move)
    {
        long revision = TransferRevision(move);
        if (info.AuthorityRevision >= revision || info.Agent == null || !info.Agent.IsActive()) return;
        if (Commander(move.Slot) == null) revision++;
        if (info.AuthorityRevision >= move.Revision)
        {
            // The transfer already happened. Preserve any subsequent dismount, panic or formation clear.
            if (!info.Agent.IsRunningAway && info.Agent.Formation != null)
                Assign(info, (int)info.Agent.Formation.FormationIndex, active: true, revision, null);
            else
            {
                registry.TryGetAgentInfo(info.Agent.MountAgent, out var mount);
                registry.TryTransferRiderAuthority(info.CurrentAuthority, info.AgentId, revision,
                    mount?.CurrentAuthority == info.CurrentAuthority ? mount.AgentId : Guid.Empty, revision);
            }
            return;
        }
        if (move.MountId != Guid.Empty && !registry.TryGetAgentInfo(move.MountId, out _))
        {
            waitingForMount[move.MountId] = info.AgentId;
            return;
        }
        if (Assign(info, move.Slot, active: true, revision, move.MountId) && info.Agent.IsRunningAway)
        {
            // The host selected this agent before the old owner's retreat crossed the decision.
            info.Agent.IsRunningAway = false;
            info.PanicNotified = false;
        }
    }

    public bool Assign(CoopAgentInfo info, int slot, bool active) => Assign(info, slot, active, null, null);

    private bool Assign(CoopAgentInfo info, int slot, bool active, long? authorityRevision, Guid? mountId)
    {
        var agent = info.Agent;
        if (plan == null || agent == null || agent.IsMount || !agent.IsActive()
            || (agent.IsRunningAway && !authorityRevision.HasValue) || IsPlayerHero(agent)) return false;

        string commander = Commander(slot);
        string owner = commander ?? session.HostControllerId;
        if (owner == null) return false;

        CoopAgentInfo mount = null;
        if (!mountId.HasValue) registry.TryGetAgentInfo(agent.MountAgent, out mount);
        else if (mountId != Guid.Empty) registry.TryGetAgentInfo(mountId.Value, out mount);
        bool riderChanged = info.CurrentAuthority != owner;
        bool mountChanged = mount != null && mount.CurrentAuthority != owner;
        long revision = authorityRevision ?? (info.AuthorityRevision + (riderChanged ? 1 : 0));
        long mountRevision = authorityRevision ?? ((mount?.AuthorityRevision ?? 0) + (mountChanged ? 1 : 0));
        if (!registry.TryTransferRiderAuthority(owner, info.AgentId, revision, mount?.AgentId ?? Guid.Empty, mountRevision))
            return false;

        bool local = session.IsOwn(owner);
        var interpolator = mission.AgentMovementHandler.Interpolator;
        if (mountChanged)
        {
            if (local) interpolator.Release(mount.Agent);
            else interpolator.Forget(mount.Agent);
        }
        if (riderChanged && !local)
        {
            interpolator.Forget(agent);
            agent.Controller = AgentControllerType.None;
            agent.SetIsAIPaused(false);
        }

        var formation = agent.Formation;
        if ((int?)formation?.FormationIndex != slot) formation = assigner.Assign(agent, slot);
        if (local && (riderChanged || agent.Controller != AgentControllerType.AI))
        {
            interpolator.Release(agent);
            agent.Controller = AgentControllerType.AI;
            if (active) AgentAiWaker.Wake(agent);
            else agent.SetIsAIPaused(true);
        }
        if (active && local && formation != null)
        {
            if (commander == null)
            {
                formation.PlayerOwner = null;
                if (formation.GetReadonlyMovementOrderReference().OrderEnum != MovementOrder.MovementOrderEnum.Charge)
                    formation.SetMovementOrder(MovementOrder.MovementOrderCharge);
            }
            else if (formation.IsAIControlled && formation.CountOfUnits == 1)
            {
                // Emptying a formation turns AI on, even when its captain keeps the seat.
                formation.PlayerOwner = Mission.Current.InitialPlayerAgent;
            }
        }
        return true;
    }
}
