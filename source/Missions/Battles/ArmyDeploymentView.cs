using Missions.Messages;
using System;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.Handlers;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

/// <summary>Reads and applies native formation controls on the local army screen.</summary>
public interface IArmyDeploymentView
{
    int SlotCount { get; }
    ArmyFormation Capture(int slot, Guid[] agents, int generation);
    void ApplySlots(ArmyFormation[] formations);
    void ApplyAssignmentsAndPlacement(ArmyFormation[] formations);
    void ApplyClaims(ArmyClaim[] claims);
    void SyncHeroes();
    void ReleaseHeroes();
    void CancelSelection();
    void UpdateHeroTargets();
    void RefreshPermissions();
    void Finish();
    void LockLayout();
}

/// <summary>Uses the native Order of Battle controls and hero pool for this mission's shared layout.</summary>
internal sealed class ArmyDeploymentView : IArmyDeploymentView
{
    private readonly OrderOfBattleVM view;
    private readonly IArmyDeploymentControls deployment;
    private readonly INetworkAgentRegistry registry;
    private bool locked;

    public int SlotCount => view._allFormations.Count;

    public ArmyDeploymentView(OrderOfBattleVM view, IArmyDeploymentControls deployment, INetworkAgentRegistry registry)
    {
        this.view = view;
        this.deployment = deployment;
        this.registry = registry;

        // The VM installs these callbacks in InitializeFormationCallbacks and clears them in OnFinalize.
        OrderOfBattleFormationItemVM.OnAcceptCaptain = item => AcceptHeroes(item, captain: true);
        OrderOfBattleFormationItemVM.OnAcceptHeroTroops = item => AcceptHeroes(item, captain: false);
        foreach (var hero in view._allHeroes)
        {
            hero.IsMainHero = hero.Agent == Mission.Current.InitialPlayerAgent;
            LimitMovement(hero);
        }

        RefreshPermissions();
        if (deployment.IsLeader)
        {
            OrderOfBattleFormationItemVM.OnFilterUseToggled += _ => deployment.LayoutChanged();
            return;
        }

        LockLayout();
    }

    public void LockLayout()
    {
        if (locked) return;
        locked = true;
        CancelSelection();
        view.IsPlayerGeneral = false;

        // Vanilla only restores the main hero to a sergeant's pool.
        OrderOfBattleHeroItemVM.OnHeroAssignedFormationChanged += hero =>
        {
            if (!hero.IsAssignedToAFormation && !view.UnassignedHeroes.Contains(hero)) view.UnassignedHeroes.Add(hero);
        };

        // Followers receive the exact split, so no local selector may redistribute soldiers.
        OrderOfBattleFormationItemVM.OnFilterUseToggled = null;
        OrderOfBattleFormationItemVM.OnFormationClassChanged = null;
        OrderOfBattleFormationClassVM.OnClassChanged = null;
        OrderOfBattleFormationClassVM.CanAdjustWeight = null;
        OrderOfBattleFormationClassVM.OnWeightAdjustedCallback = null;
        foreach (var item in view._allFormations)
        {
            item.IsControlledByPlayer = false;
            item.OnSizeChanged();
        }
        view.RefreshWeights();
        view.DeselectAllFormations();
    }

    public void RefreshPermissions()
    {
        // Check native restrictions last so a missing troop class can still disable the leader's Ready.
        view.CanStartMission = deployment.CanReady;
        if (view.CanStartMission && deployment.IsLeader) view.RefreshMissingFormations();
        var ownHero = view._allHeroes.FirstOrDefault(hero => hero.IsMainHero);
        if (ownHero != null) ownHero.IsDisabled = !deployment.CanClaim;
    }

    public void Finish() => view.ExecuteBeginMission();

    private void LimitMovement(OrderOfBattleHeroItemVM hero) =>
        hero.IsDisabled = !hero.IsMainHero && !deployment.CanMoveNpc(hero.Agent);

    // The native screen lists its heroes once, when it opens. Match it to the battle before changing any assignment.
    public void SyncHeroes()
    {
        foreach (var hero in view._allHeroes.ToArray())
            if (!registry.TryGetAgentInfo(hero.Agent, out _)) RemoveHero(hero);
        foreach (var agent in Mission.Current.PlayerTeam.GetHeroAgents())
        {
            if (!deployment.IsOwnArmyAgent(agent) || !registry.TryGetAgentInfo(agent, out _)) continue;
            if (view._allHeroes.All(hero => hero.Agent != agent)) AddHero(agent);
        }
    }

    private void RemoveHero(OrderOfBattleHeroItemVM hero)
    {
        view._allHeroes.Remove(hero);
        if (view._selectedHeroes.Contains(hero)) CancelSelection();
        // Unassignment would otherwise move the removed agent to its initial formation.
        hero.InitialFormation = null;
        view.ClearHeroAssignment(hero);
        view.UnassignedHeroes.Remove(hero);
    }

    private void AddHero(Agent agent)
    {
        var hero = new OrderOfBattleHeroItemVM(agent);
        LimitMovement(hero);
        hero.SetInitialFormation(view._allFormations.FirstOrDefault(item => item.Formation == agent.Formation)
            ?? view._allFormations.FirstOrDefault(item => item.HasFormation));
        view._allHeroes.Add(hero);
        view.UnassignedHeroes.Add(hero);
    }

    public void UpdateHeroTargets()
    {
        SyncHeroes();
        var hero = view.LastSelectedHeroItem;
        foreach (var item in view._allFormations)
        {
            item.IsAcceptingCaptain = view.SelectedHeroCount == 1 && item.HasFormation
                && deployment.CanTakeCaptainSeat(hero.IsMainHero, item.Captain?.Agent);
            if (!deployment.IsLeader)
                item.IsAcceptingHeroTroops = item.IsAcceptingCaptain && !item.HeroTroops.Contains(hero);
        }
    }

    public void ReleaseHeroes() => AcceptHeroes(null, captain: false);

    private void AcceptHeroes(OrderOfBattleFormationItemVM target, bool captain)
    {
        SyncHeroes();
        if (target?.HasFormation == false || (captain && view._selectedHeroes.Count != 1))
        {
            CancelSelection();
            return;
        }

        foreach (var hero in view._selectedHeroes)
        {
            if (hero.IsDisabled || (captain && !deployment.CanTakeCaptainSeat(hero.IsMainHero, target.Captain?.Agent))) continue;
            if (hero.IsMainHero)
            {
                deployment.RequestClaim(target?.Formation.Index ?? ArmyFormation.UnassignedSlot, captain);
            }
            else if (deployment.CanEdit)
            {
                AssignHero(hero, target, captain);
                deployment.LayoutChanged();
            }
        }
        CancelSelection();
    }

    public void CancelSelection()
    {
        if (!view.HasSelectedHeroes) return;
        foreach (var hero in view._selectedHeroes) hero.IsShown = true;
        view.ExecuteClearHeroSelection();
    }

    public ArmyFormation Capture(int slot, Guid[] agents, int generation)
    {
        var item = view._allFormations[slot];
        var formation = item.Formation;
        var filters = item.FilterItems.Where(f => f.IsActive).Select(f => f.FilterType).ToArray();
        var support = item.HeroTroops.Select(NpcId).Where(id => id != Guid.Empty).ToArray();
        Vec2 position = default;
        Vec2 direction = default;
        float width = 0;
        if (formation.CountOfUnits > 0 && formation.OrderPositionIsValid)
        {
            position = formation.OrderPosition;
            direction = formation.Direction;
            width = formation.Width;
        }
        return new ArmyFormation(slot, agents, item.GetOrderOfBattleClass(), generation, filters,
            NpcId(item.Captain), support, position, direction, width, formation.ArrangementOrder.OrderEnum);
    }

    private Guid NpcId(OrderOfBattleHeroItemVM hero)
    {
        if (hero.Agent == null || !deployment.IsOwnArmyAgent(hero.Agent) || deployment.PlayerController(hero.Agent) != null) return Guid.Empty;
        return registry.TryGetAgentInfo(hero.Agent, out var info) ? info.AgentId : Guid.Empty;
    }

    public void ApplySlots(ArmyFormation[] formations)
    {
        SyncHeroes();
        foreach (var slot in formations)
        {
            if (slot.IsUnassigned) continue;

            var item = view._allFormations[slot.Slot];
            if (slot.Class == DeploymentFormationClass.Unset) item.FormationClassSelector.SelectedIndex = 0;
            else item.RefreshFormation(item.Formation, slot.Class, mustExist: true);
            foreach (var filter in item.FilterItems)
                filter.IsActive = slot.Filters?.Contains(filter.FilterType) == true;

            // Unassignment sends a hero to their initial formation. Do it before applying membership.
            if (item.HasCaptain && deployment.PlayerController(item.Captain.Agent) == null && NpcId(item.Captain) != slot.Captain)
                item.UnassignCaptain();
            for (int i = item.HeroTroops.Count - 1; i >= 0; i--)
            {
                var hero = item.HeroTroops[i];
                if (deployment.PlayerController(hero.Agent) == null && slot.Support?.Contains(NpcId(hero)) != true)
                    item.RemoveHeroTroop(hero);
            }
        }
    }

    public void ApplyAssignmentsAndPlacement(ArmyFormation[] formations)
    {
        foreach (var slot in formations)
        {
            if (slot.IsUnassigned) continue;
            var item = view._allFormations[slot.Slot];
            if (slot.Captain != Guid.Empty)
                AssignNpc(slot.Captain, item, captain: true);
            foreach (var id in slot.Support ?? Array.Empty<Guid>()) AssignNpc(id, item, captain: false);

            if (slot.Width <= 0 || item.Formation.CountOfUnits == 0) continue;
            var position = new WorldPosition(Mission.Current.Scene, UIntPtr.Zero,
                new Vec3(slot.Position.x, slot.Position.y, 0), hasValidZ: false);
            item.Formation.SetArrangementOrder(new ArrangementOrder(slot.Arrangement));
            item.Formation.SetFormOrder(FormOrder.FormOrderCustom(slot.Width));
            item.Formation.SetMovementOrder(MovementOrder.MovementOrderMove(position));
            item.Formation.SetFacingOrder(FacingOrder.FacingOrderLookAtDirection(slot.Direction));
        }
        foreach (var item in view._allFormations) item.OnSizeChanged();
        view.RefreshWeights();
        view.OnUnitDeployed();
        Mission.Current.GetMissionBehavior<BattleDeploymentHandler>().ForceUpdateAllUnits();
    }

    private void AssignNpc(Guid id, OrderOfBattleFormationItemVM target, bool captain)
    {
        if (!registry.TryGetAgentInfo(id, out var info)) return;
        var hero = view._allHeroes.FirstOrDefault(h => h.Agent == info.Agent);
        if (hero != null) AssignHero(hero, target, captain);
    }

    public void ApplyClaims(ArmyClaim[] claims)
    {
        SyncHeroes();
        foreach (var hero in view._allHeroes)
        {
            if (deployment.PlayerController(hero.Agent) is string player)
            {
                var claim = claims.FirstOrDefault(c => c.ControllerId == player);
                var target = claim == null ? null : view._allFormations[claim.Slot];
                bool captain = claim?.Captain == true;
                // The displaced NPC leaves the leader's layout, so it must be shared again.
                if (captain && deployment.IsLeader && target.HasCaptain && deployment.PlayerController(target.Captain.Agent) == null)
                    deployment.LayoutChanged();
                AssignHero(hero, target, captain);
            }
        }
    }

    private void AssignHero(OrderOfBattleHeroItemVM hero, OrderOfBattleFormationItemVM target, bool captain)
    {
        if (hero.CurrentAssignedFormationItem == target && hero.IsLeadingAFormation == captain) return;

        view.ClearHeroAssignment(hero);
        if (captain) view.AssignCaptain(hero.Agent, target);
        else target?.AddHeroTroop(hero);
    }
}
