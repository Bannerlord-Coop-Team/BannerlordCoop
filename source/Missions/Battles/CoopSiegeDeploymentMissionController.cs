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
        _authorityWait += dt;
        if (!SiegeMissionAuthorityGate.IsAuthorityKnown && _authorityWait < AuthorityWaitDeadline) return;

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
        var relief = Mission.GetMissionBehavior<SiegeReliefDeployment>();
        if (!_entryPrepared && relief != null)
        {
            var deployment = Mission.GetMissionBehavior<CoopBattleController>().SiegeDeployment;
            // The join-info marker follows the last agent batch, even for a peer with no agents.
            // A missing replay must neither stall deployment nor let us pick an unseen occupied flank.
            bool ready = deployment.IsReady(relief);
            if (!ready && _authorityWait < AuthorityWaitDeadline) return;

            if (!deployment.TryEnter(relief))
            {
                _invalidEntry = true;
                Logger.Error("[BattleSync] Siege deployment refused (ready={Ready}, defender flank={RequiresDefenderFlank}, elapsed={Seconds}s)",
                    ready, relief.RequiresDefenderFlank, _authorityWait);
                var message = ready
                    ? new TextObject("{=str_coop_siege_relief_no_exterior}No safe position was found outside the walls. Returning to the campaign map.")
                    : new TextObject("{=str_coop_siege_relief_replay_timeout}Timed out waiting for the other players. Returning to the campaign map.");
                MessageBroker.Instance.Publish(this, new ShowLocalizedInformation(message));
                Mission.EndMission();
                return;
            }
        }

        _entryPrepared = true;
        base.OnMissionTick(dt);
    }

    public override void OnSetupTeamsFinished()
    {
        // Native general frames place a defending hero inside the castle.
        if (Mission.GetMissionBehavior<SiegeReliefDeployment>()?.EnterOutside != true)
            base.OnSetupTeamsFinished();
    }

    private const float AuthorityWaitDeadline = 15f;
    private float _authorityWait;
    private bool _deployedWithoutAuthority;
}
