using System;
using System.Linq;
using Common.Logging;
using Missions.Battles;
using SandBox.Tournaments.MissionLogics;
using Serilog;
using Serilog.Events;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Tournaments;

public delegate void TournamentHitProgressionRecorder(
    Agent affectedAgent,
    Agent affectorAgent,
    WeaponComponentData attackerWeapon,
    in Blow blow,
    in AttackCollisionData collisionData,
    float shotDifficulty);

public delegate void TournamentGuardReactionRecorder(
    Agent affectedAgent,
    Agent affectorAgent,
    bool isBlocked,
    in Blow blow,
    in AttackCollisionData collisionData);

/// <summary>Native fight rules with result authority handled by the coop tournament controller.</summary>
public class CoopTournamentFightMissionController : TournamentFightMissionController
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopTournamentFightMissionController>();
    private const float ReengageAfterSeconds = 15f;
    private const float MovementSampleIntervalSeconds = 1f;
    private float secondsWithoutContact;
    private float secondsUntilStallResume;
    private string stallDiagnosticsMatchId;
    private float movementSampleElapsed;
    private Func<bool> shouldProcessAgentRemoval = () => true;
    private Func<bool> leaveAllowedProvider = () => false;
    private TournamentHitProgressionRecorder hitProgressionRecorder;
    private TournamentGuardReactionRecorder guardReactionRecorder;

    public CoopTournamentFightMissionController(CultureObject culture)
        : base(culture)
    {
    }

    /// <summary>Raises newly spawned contestants with nonpositive health to 1 HP.</summary>
    public void RaiseZeroHealthContestants()
    {
        foreach (Agent agent in _currentTournamentAgents)
        {
            if (agent.Health <= 0f)
                agent.Health = 1f;
        }
    }

    internal void StartStallDiagnostics(string matchId)
    {
        secondsWithoutContact = 0f;
        secondsUntilStallResume = ReengageAfterSeconds;
        stallDiagnosticsMatchId = matchId;
        movementSampleElapsed = 0f;
    }

    internal void ResetRecovery()
    {
        secondsWithoutContact = 0f;
        secondsUntilStallResume = 0f;
        stallDiagnosticsMatchId = null;
    }

    private void ResetCombatTimer(Agent agent, Agent other, string reason)
    {
        if (stallDiagnosticsMatchId != null)
            Logger.Debug(
                "[Tournament] Combat clock reset in {MatchId}: agent={AgentIndex}, other={OtherIndex}, reason={Reason}, idleSeconds={IdleSeconds:0.00}",
                stallDiagnosticsMatchId, agent.Index, other?.Index, reason, secondsWithoutContact);
        secondsWithoutContact = 0f;
    }

    internal void ReengageIdleContestants(float dt)
    {
        secondsWithoutContact += dt;
        if (stallDiagnosticsMatchId != null && Logger.IsEnabled(LogEventLevel.Debug))
            SampleContestantMovement(dt);

        // Contestants can still land hits while paused, so resume on a separate timer.
        bool resumingStall = secondsUntilStallResume > 0f;
        if (resumingStall)
        {
            secondsUntilStallResume -= dt;
            if (secondsUntilStallResume > 0f) return;
        }
        else if (secondsWithoutContact < ReengageAfterSeconds) return;
        secondsWithoutContact = 0f;

        foreach (Agent agent in _currentTournamentAgents)
        {
            if (!agent.IsActive() || !agent.IsAIControlled) continue;

            // Different tournament teams can share the same battle side.
            Vec3 position = agent.Position;
            Agent opponent = _currentTournamentAgents
                .Where(other => other.Team != agent.Team && other.IsActive())
                .OrderBy(other => other.Position.DistanceSquared(position))
                .FirstOrDefault();
            if (opponent == null && !resumingStall) continue;

            AgentAiWaker.Wake(agent);
            agent.SetTargetAgent(opponent);
            if (stallDiagnosticsMatchId != null)
                Logger.Debug(
                    "[Tournament] AI retargeted in {MatchId}: agent={AgentIndex}, target={TargetIndex}, reason={Reason}",
                    stallDiagnosticsMatchId, agent.Index, opponent?.Index, resumingStall ? "resume" : "idle");
        }
    }

    private void SampleContestantMovement(float dt)
    {
        movementSampleElapsed += dt;
        if (movementSampleElapsed < MovementSampleIntervalSeconds) return;
        movementSampleElapsed %= MovementSampleIntervalSeconds;

        var contestants = _currentTournamentAgents
            .Where(agent => agent.IsActive())
            .Select(agent =>
            {
                float speed = (agent.MountAgent ?? agent).GetRealGlobalVelocity().AsVec2.Length;
                return FormattableString.Invariant($"{agent.Index}:speed={speed:0.000},paused={agent.IsPaused}");
            });
        Logger.Debug(
            "[Tournament] Contestant movement sample in {MatchId}: idleSeconds={IdleSeconds:0.00}, contestants={Contestants}",
            stallDiagnosticsMatchId, secondsWithoutContact, string.Join(" | ", contestants));
    }

    public void SetAgentRemovalProvider(Func<bool> provider)
    {
        shouldProcessAgentRemoval = provider ?? (() => true);
    }

    public void SetLeaveAllowedProvider(Func<bool> provider)
    {
        leaveAllowedProvider = provider ?? (() => false);
    }

    public void SetHitProgressionRecorder(TournamentHitProgressionRecorder recorder)
    {
        hitProgressionRecorder = recorder;
    }

    public void SetGuardReactionRecorder(
        TournamentGuardReactionRecorder recorder)
    {
        guardReactionRecorder = recorder;
    }

    public override void OnAgentRemoved(
        Agent affectedAgent,
        Agent affectorAgent,
        AgentState agentState,
        KillingBlow killingBlow)
    {
        // Spectators fade out during a live match but have no participant for vanilla to score.
        if (!shouldProcessAgentRemoval() || !_currentTournamentAgents.Contains(affectedAgent)) return;
        ResetCombatTimer(affectedAgent, affectorAgent, "knockout");
        base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, killingBlow);
    }

    public override void OnScoreHit(
        Agent affectedAgent,
        Agent affectorAgent,
        WeaponComponentData attackerWeapon,
        bool isBlocked,
        bool isSiegeEngineHit,
        in Blow blow,
        in AttackCollisionData collisionData,
        float damagedHp,
        float hitDistance,
        float shotDifficulty)
    {
        if (affectorAgent?.IsMount == true && affectorAgent.RiderAgent != null)
            affectorAgent = affectorAgent.RiderAgent;

        // A blocked spectator throw also reaches OnScoreHit without going through RegisterBlow.
        Agent target = affectedAgent?.IsMount == true ? affectedAgent.RiderAgent : affectedAgent;
        if (target?.IsActive() == true && affectorAgent?.IsActive() == true && target.Team != affectorAgent.Team &&
            _currentTournamentAgents.Contains(target) && _currentTournamentAgents.Contains(affectorAgent))
            ResetCombatTimer(target, affectorAgent, isBlocked ? "block" : "hit");

        guardReactionRecorder?.Invoke(
            affectedAgent,
            affectorAgent,
            isBlocked,
            in blow,
            in collisionData);
        hitProgressionRecorder?.Invoke(
            affectedAgent,
            affectorAgent,
            attackerWeapon,
            in blow,
            in collisionData,
            shotDifficulty);
    }

    public override InquiryData OnEndMissionRequest(out bool canPlayerLeave)
    {
        canPlayerLeave = leaveAllowedProvider?.Invoke() ?? false;
        return null;
    }
}
