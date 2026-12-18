using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.Handlers;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

[HarmonyPatchCategory(MissionModule.ArmyPatchCategory)]
[HarmonyPatch(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.Initialize))]
internal static class ArmyDeploymentPatches
{
    private static void Postfix(OrderOfBattleVM __instance)
    {
        var deployment = Mission.Current?.GetMissionBehavior<CoopBattleController>()?.Deployment.ArmyDeployment;
        if (deployment?.Army != null) deployment.Bind(__instance);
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
        base.OnBattleSideSpawned(PlayerTeam.Side);
        army.OpenLayout();
    }
}
