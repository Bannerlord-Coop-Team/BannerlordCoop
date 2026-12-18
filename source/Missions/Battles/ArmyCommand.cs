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
    void RefreshAuthority();
    string Commander(int slot);
    bool CanOrder(int slot);
    bool IsPlayerHero(Agent agent);
    bool Assign(CoopAgentInfo info, int slot, bool active, long? authorityRevision = null, long? mountAuthorityRevision = null);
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
        this.plan = plan;
        this.unavailable = unavailable;
    }

    public void Apply(NetworkArmyPlan plan, ISet<string> unavailable)
    {
        Bind(plan, unavailable);
        // A partial freeze and a host adoption can advance different copies by different amounts.
        // Fence recovered assignments above both paths in the new host's epoch.
        long? revision = plan.HostEpoch > 1 ? (long)plan.HostEpoch << 32 : null;
        foreach (var formation in plan.Layout.Formations ?? Array.Empty<ArmyFormation>())
        {
            if (formation.Slot < 0) continue;
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
                if (registry.TryGetAgentInfo(id, out var info))
                    Assign(info, formation.Slot, active: false, revision, revision);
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
            Guid captainId = claim?.AgentId ?? plan.Layout.Formations?.FirstOrDefault(f => f.Slot == slot)?.Captain ?? Guid.Empty;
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

    public bool Assign(CoopAgentInfo info, int slot, bool active, long? authorityRevision = null,
        long? mountAuthorityRevision = null)
    {
        var agent = info.Agent;
        if (plan == null || agent == null || agent.IsMount || !agent.IsActive() || agent.IsRunningAway || IsPlayerHero(agent)) return false;

        string commander = Commander(slot);
        string owner = commander ?? session.HostControllerId;
        if (owner == null) return false;

        registry.TryGetAgentInfo(agent.MountAgent, out var mount);
        bool riderChanged = info.CurrentAuthority != owner;
        bool mountChanged = mount != null && mount.CurrentAuthority != owner;
        long revision = authorityRevision ?? (info.AuthorityRevision + (riderChanged ? 1 : 0));
        long mountRevision = mountAuthorityRevision ?? ((mount?.AuthorityRevision ?? 0) + (mountChanged ? 1 : 0));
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
