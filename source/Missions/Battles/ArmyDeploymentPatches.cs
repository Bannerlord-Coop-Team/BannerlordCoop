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
    // Outside a player-led army this is null and the patches leave native controls alone.
    private static IArmyDeploymentControls LocalArmyControls
    {
        get
        {
            var deployment = Mission.Current?.GetMissionBehavior<CoopBattleController>()?.ArmyDeployment;
            return deployment?.Army == null ? null : deployment;
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.Initialize))]
    private static void Bind(OrderOfBattleVM __instance)
    {
        var battle = Mission.Current?.GetMissionBehavior<CoopBattleController>();
        if (battle?.ArmyDeployment.Army == null) return;
        var controls = battle.ArmyDeployment;
        controls.Bind(new ArmyDeploymentView(__instance, controls, battle.MissionComponent.AgentRegistry));
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SPOrderOfBattleVM), nameof(SPOrderOfBattleVM.LoadConfiguration))]
    private static bool LoadPreferences() => LocalArmyControls == null;

    [HarmonyPrefix, HarmonyPatch(typeof(SPOrderOfBattleVM), nameof(SPOrderOfBattleVM.SaveConfiguration))]
    private static bool SavePreferences() => LocalArmyControls == null;

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.DistributeAllTroops))]
    private static bool DistributeInitialTroops()
    {
        var deployment = LocalArmyControls;
        return deployment == null || deployment.IsLeader;
    }

    // Select All Heroes and drag initiation both enter here, including for disabled portraits.
    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.SelectHeroItem))]
    private static bool SelectHero(OrderOfBattleHeroItemVM heroItem) => LocalArmyControls == null || !heroItem.IsDisabled;

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.UpdateHeroItemSelection))]
    private static void UpdateHeroTargets() => LocalArmyControls?.View?.UpdateHeroTargets();

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAcceptHeroes))]
    private static bool ReleaseHeroes()
    {
        var view = LocalArmyControls?.View;
        if (view == null) return true;
        view.ReleaseHeroes();
        return false;
    }

    // Clearing a slot's class unassigns its heroes natively, including any that left the battle.
    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleFormationItemVM), nameof(OrderOfBattleFormationItemVM.OnClassChanged))]
    private static void SyncHeroes() => LocalArmyControls?.View?.SyncHeroes();

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleFormationItemVM), nameof(OrderOfBattleFormationItemVM.OnClassChanged))]
    private static void RebuildSlot(OrderOfBattleFormationItemVM __instance)
    {
        var deployment = LocalArmyControls;
        if (deployment == null || !deployment.CanEdit || __instance.Formation == null) return;
        deployment.SlotRebuilt(__instance.Formation.Index);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.RefreshMissingFormations))]
    private static void LimitReady(OrderOfBattleVM __instance)
    {
        var deployment = LocalArmyControls;
        if (deployment != null && !deployment.CanReady) __instance.CanStartMission = false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteBeginMission))]
    private static bool Ready(OrderOfBattleVM __instance)
    {
        var deployment = LocalArmyControls;
        if (deployment == null || deployment.CanFinish) return true;
        if (__instance.CanStartMission) deployment.RequestReady();
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DeploymentMissionController), nameof(DeploymentMissionController.FinishDeployment))]
    private static bool FinishDeployment()
    {
        var deployment = LocalArmyControls;
        return deployment == null || deployment.CanFinish;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAutoDeploy))]
    private static bool Reset()
    {
        var deployment = LocalArmyControls;
        if (deployment == null) return true;
        if (!deployment.CanEdit) return false;
        deployment.LayoutReset();
        return true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(MissionOrderTroopControllerVM), nameof(MissionOrderTroopControllerVM.ExecuteConfirmTransfer))]
    private static bool ConfirmTransfer(MissionOrderTroopControllerVM __instance)
    {
        var deployment = LocalArmyControls;
        // Native confirm checks neither flag, so a repeated or invalid confirm would send another request.
        return deployment == null || !deployment.IsActive || (__instance.IsTransferActive && __instance.IsTransferValid);
    }

    // Vanilla closes the order menu when the player falls, but leaves an open transfer on screen. Its slots are AI now.
    [HarmonyPostfix, HarmonyPatch(typeof(MissionOrderVM), nameof(MissionOrderVM.MissionOnMainAgentChanged))]
    private static void CloseTransferAfterFalling(MissionOrderVM __instance)
    {
        if (LocalArmyControls == null || Mission.Current.MainAgent != null || !__instance.TroopController.IsTransferActive) return;
        __instance.TroopController.ExecuteCancelTransfer();
        // Cancelling expects an open order menu and turns troop placement back on.
        __instance.IsTroopPlacingActive = false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OrderController), nameof(OrderController.SetOrderWithFormationAndNumber))]
    private static bool Transfer(OrderController __instance, OrderType orderType, Formation orderFormation, int number)
    {
        if (orderType != OrderType.Transfer) return true;
        var battle = Mission.Current?.GetMissionBehavior<CoopBattleController>();
        if (battle == null || !battle.ArmyDeployment.IsActive) return true;
        if (__instance != Mission.Current.PlayerTeam?.PlayerOrderController) return true;
        var sources = __instance.SelectedFormations.Select(f => (int)f.FormationIndex).ToArray();
        battle.ArmyPlans.RequestTransfer(sources, (int)orderFormation.FormationIndex, number);
        return false;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.OnOrderIssued))]
    private static void PlacementChanged() => LocalArmyControls?.LayoutChanged();

    [HarmonyPrefix, HarmonyPatch(typeof(OrderController), nameof(OrderController.IsFormationSelectable),
        new[] { typeof(Formation), typeof(Agent) })]
    private static bool AllowPlacement(OrderController __instance, Formation formation)
    {
        var deployment = LocalArmyControls;
        if (deployment == null || __instance != Mission.Current.PlayerTeam?.PlayerOrderController) return true;
        return deployment.CanSelectFormation((int)formation.FormationIndex);
    }
}
