using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.Handlers;

namespace Missions.Battles;

/// <summary>Order of Battle reads agents once on opening. Let native team setup finish before waiting for peers.</summary>
public class CoopBattleDeploymentHandler : BattleDeploymentHandler
{
    private IArmyDeploymentControls pending;

    public CoopBattleDeploymentHandler(bool isPlayerAttacker) : base(isPlayerAttacker) { }

    public override void OnBattleSideSpawned(BattleSideEnum side)
    {
        var army = Mission.GetMissionBehavior<CoopBattleController>()?.ArmyDeployment;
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
