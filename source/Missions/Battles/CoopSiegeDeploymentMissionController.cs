using Common.Logging;
using Common.Messaging;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using Serilog;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Coop <see cref="SiegeDeploymentMissionController"/> with the same sizing gate as
/// <see cref="CoopBattleDeploymentMissionController"/>: the native one-time team/command setup runs on
/// the first tick regardless of troops, but in coop a late reserve would run it against empty teams.
/// Everything siege-specific (deployment points, AI weapon deployment, ladder disabling,
/// reinforcement re-enable) is inherited.
/// </summary>
public class CoopSiegeDeploymentMissionController : SiegeDeploymentMissionController
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopSiegeDeploymentMissionController>();
    private CoopBattleMissionSpawnHandler _spawnHandler;
    private bool _invalidEntry;
    private bool _entryPrepared;

    public CoopSiegeDeploymentMissionController(bool isPlayerAttacker)
        : base(isPlayerAttacker)
    {
    }

    public override void OnBehaviorInitialize()
    {
        base.OnBehaviorInitialize();
        _spawnHandler = base.Mission.GetMissionBehavior<CoopBattleMissionSpawnHandler>();
    }

    public override void OnMissionTick(float dt)
    {
        // Hold SetupTeams until the sides are sized, matching CoopBattleDeploymentMissionController.
        if (_spawnHandler != null && !_spawnHandler.IsSized) return;

        // Also hold until the host election result is known: SetupTeams runs the one-shot siege
        // engine auto-deploys, which the deployment patches suppress on non-authority clients — an
        // unknown-authority run would suppress them everywhere. Bounded so a lost election reply
        // cannot stall the mission in deployment forever.
        _entryWait += dt;
        if (!SiegeMissionAuthorityGate.IsAuthorityKnown && _entryWait < EntryWaitDeadline) return;

        if (!SiegeMissionAuthorityGate.IsAuthorityKnown) _deployedWithoutAuthority = true;

        // The deadline path ran the one-shot auto-deploys suppressed everywhere; when the election
        // result lands late, the authority re-runs them once (still in deployment, so the placements
        // replicate normally) instead of leaving the siege engineless.
        if (_deployedWithoutAuthority && SiegeMissionAuthorityGate.IsAuthorityKnown)
        {
            _deployedWithoutAuthority = false;
            if (SiegeMissionAuthorityGate.IsLocalAuthority && Mission.Mode == MissionMode.Deployment)
            {
                _siegeDeploymentHandler.DeployAllSiegeWeaponsOfPlayer();
                _siegeDeploymentHandler.DeployAllSiegeWeaponsOfAi();
            }
        }

        if (_invalidEntry) return;
        if (!_entryPrepared && !TryPrepareEntry()) return;
        _entryPrepared = true;
        base.OnMissionTick(dt);
    }

    private bool TryPrepareEntry()
    {
        var relief = Mission.GetMissionBehavior<SiegeReliefDeployment>();
        if (relief == null) return true;

        var deployment = Mission.GetMissionBehavior<CoopBattleController>().SiegeDeployment;
        var result = deployment.TryEnter(relief, deadlinePassed: _entryWait >= EntryWaitDeadline);
        if (result == SiegeEntryResult.Waiting) return false;
        if (result == SiegeEntryResult.Entered) return true;

        _invalidEntry = true;
        Logger.Error("[BattleSync] Siege deployment refused (reason={Reason}, defender flank={RequiresDefenderFlank}, elapsed={Seconds}s)",
            result, relief.RequiresDefenderFlank, _entryWait);
        var message = result == SiegeEntryResult.ReplayTimeout
            ? new TextObject("{=str_coop_siege_relief_replay_timeout}Timed out waiting for the other players. Returning to the campaign map.")
            : new TextObject("{=str_coop_siege_relief_no_exterior}No safe position was found outside the walls. Returning to the campaign map.");
        MessageBroker.Instance.Publish(this, new ShowLocalizedInformation(message));
        Mission.EndMission();
        return false;
    }

    public override void OnSetupTeamsFinished()
    {
        // Native general frames place a defending hero inside the castle.
        if (Mission.GetMissionBehavior<SiegeReliefDeployment>()?.EnterOutside != true)
            base.OnSetupTeamsFinished();
    }

    private const float EntryWaitDeadline = 15f;
    private float _entryWait;
    private bool _deployedWithoutAuthority;
}
