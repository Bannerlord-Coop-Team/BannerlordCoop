using HarmonyLib;
using System.Linq;
using TaleWorlds.MountAndBlade.ViewModelCollection.Order;
using SandBox.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.Handlers;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

/// <summary>Routes native deployment and transfer actions through the active army mission.</summary>
[HarmonyPatchCategory(MissionModule.ArmyPatchCategory)]
[HarmonyPatch]
internal static class ArmyDeploymentPatches
{
    private static IArmyDeployment Active
    {
        get
        {
            var deployment = Mission.Current?.GetMissionBehavior<CoopBattleController>()?.Deployment.ArmyDeployment;
            return deployment?.Army == null ? null : deployment;
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void BeforeHealthChange(Agent __instance, out float __state) => __state = __instance.Health;

    [HarmonyPostfix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void HealthChanged(Agent __instance, float __state)
    {
        if (__instance.Health > 0 && __instance.Health < __state)
            Mission.Current?.GetMissionBehavior<CoopBattleController>()?.Deployment.ArmyDeployment
                .SendHealth(__instance, __state - __instance.Health);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.Initialize))]
    private static void Bind(OrderOfBattleVM __instance) => Active?.Bind(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(SPOrderOfBattleVM), nameof(SPOrderOfBattleVM.LoadConfiguration))]
    private static bool LoadPreferences() => Active == null;

    [HarmonyPrefix, HarmonyPatch(typeof(SPOrderOfBattleVM), nameof(SPOrderOfBattleVM.SaveConfiguration))]
    private static bool SavePreferences() => Active == null;

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.DistributeAllTroops))]
    private static bool DistributeInitialTroops() => Active?.IsLeader != false;

    // Select All Heroes and drag initiation both enter here, including for disabled portraits.
    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.SelectHeroItem))]
    private static bool SelectHero(OrderOfBattleHeroItemVM heroItem) => Active == null || !heroItem.IsDisabled;

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.UpdateHeroItemSelection))]
    private static void UpdateHeroTargets() => Active?.View?.UpdateHeroTargets();

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAcceptHeroes))]
    private static bool ReleaseHeroes()
    {
        var view = Active?.View;
        if (view == null) return true;
        view.ReleaseHeroes();
        return false;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleFormationItemVM), nameof(OrderOfBattleFormationItemVM.OnClassChanged))]
    private static void RebuildSlot(OrderOfBattleFormationItemVM __instance)
    {
        var deployment = Active;
        if (deployment?.CanEdit != true || __instance.Formation == null) return;
        deployment.View.CancelSelection();
        deployment.LayoutChanged(__instance.Formation.Index);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.RefreshMissingFormations))]
    private static void LimitReady(OrderOfBattleVM __instance)
    {
        if (Active?.CanReady == false) __instance.CanStartMission = false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteBeginMission))]
    private static bool Ready(OrderOfBattleVM __instance)
    {
        var deployment = Active;
        if (deployment == null || deployment.CanFinish) return true;
        if (__instance.CanStartMission) deployment.RequestReady();
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DeploymentMissionController), nameof(DeploymentMissionController.FinishDeployment))]
    private static bool FinishDeployment() => Active?.CanFinish != false;

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAutoDeploy))]
    private static bool Reset()
    {
        var deployment = Active;
        if (deployment == null) return true;
        if (!deployment.CanEdit) return false;
        deployment.View.CancelSelection();
        deployment.LayoutChanged(reset: true);
        return true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(MissionOrderTroopControllerVM), nameof(MissionOrderTroopControllerVM.ExecuteConfirmTransfer))]
    private static bool ConfirmTransfer(MissionOrderTroopControllerVM __instance) =>
        Active?.IsActive != true || (__instance.IsTransferActive && __instance.IsTransferValid);

    [HarmonyPrefix, HarmonyPatch(typeof(OrderController), nameof(OrderController.SetOrderWithFormationAndNumber))]
    private static bool Transfer(OrderController __instance, OrderType orderType, Formation orderFormation, int number)
    {
        if (orderType != OrderType.Transfer || __instance != Mission.Current?.PlayerTeam?.PlayerOrderController) return true;
        var deployment = Active;
        if (deployment?.IsActive != true) return true;
        var sources = __instance.SelectedFormations.Select(f => (int)f.FormationIndex).ToArray();
        deployment.RequestTransfer(sources, (int)orderFormation.FormationIndex, number);
        return false;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.OnOrderIssued))]
    private static void PlacementChanged() => Active?.LayoutChanged();

    [HarmonyPrefix, HarmonyPatch(typeof(OrderController), nameof(OrderController.IsFormationSelectable),
        new[] { typeof(Formation), typeof(Agent) })]
    private static bool AllowPlacement(OrderController __instance, Formation formation)
    {
        var mission = Mission.Current;
        if (__instance != mission?.PlayerTeam?.PlayerOrderController) return true;
        var deployment = mission.GetMissionBehavior<CoopBattleController>()?.Deployment;
        var army = deployment?.ArmyDeployment;
        if (army?.Army == null) return true;
        if (deployment.IsCommitted) return army.Command.CanOrder((int)formation.FormationIndex);
        return army.View == null || army.CanEdit;
    }
}

/// <summary>Order of Battle reads agents once on opening. Let native team setup finish before waiting for peers.</summary>
public class CoopBattleDeploymentHandler : BattleDeploymentHandler
{
    private IArmyDeployment pending;

    public CoopBattleDeploymentHandler(bool isPlayerAttacker) : base(isPlayerAttacker) { }

    public override void OnBattleSideSpawned(BattleSideEnum side)
    {
        var army = Mission.GetMissionBehavior<CoopBattleController>()?.Deployment.ArmyDeployment;
        if (side == PlayerTeam.Side && army?.Army != null)
        {
            pending = army;
            return;
        }
        base.OnBattleSideSpawned(side);
    }

    public override void OnMissionTick(float dt)
    {
        base.OnMissionTick(dt);
        if (pending?.IsRosterReady != true) return;

        var army = pending;
        pending = null;
        if (!army.IsActive) base.OnBattleSideSpawned(PlayerTeam.Side);
        army.OpenLayout();
    }
}
