using System;
using System.Linq;
using Common.Logging;
using Missions.Battles;
using SandBox.Tournaments.MissionLogics;
using Serilog;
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
    internal const float ReengageAfterSeconds = 15f;
    internal const float AiStallSeconds = 15f;
    private float secondsWithoutContact;
    private float secondsUntilStallResume;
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

    private bool IsBoutBeingFought =>
        _match != null && !_isSimulated && !_forceEndMatch && !_cheerStarted &&
        _endTimer == null && CheckIfIsThereAnyEnemies();

    private bool IsAiStalled => secondsUntilStallResume > 0f;

    private static bool IsActiveAi(Agent agent) => agent.IsActive() && agent.IsAIControlled;

    internal bool TryStartAiStall(out int paused)
    {
        paused = 0;
        if (!IsBoutBeingFought) return false;

        foreach (Agent agent in _currentTournamentAgents)
        {
            if (!IsActiveAi(agent)) continue;
            agent.SetTargetAgent(null);
            agent.SetIsAIPaused(true);
            paused++;
        }

        secondsWithoutContact = 0f;
        secondsUntilStallResume = AiStallSeconds;
        return true;
    }

    internal void ResetRecovery()
    {
        secondsWithoutContact = 0f;
        secondsUntilStallResume = 0f;
    }

    internal void TickRecovery(float dt)
    {
        if (!IsBoutBeingFought) return;

        if (IsAiStalled)
            ResumeStalledAi(dt);
        else
            ReengageIdleContestants(dt);
    }

    private void ReengageIdleContestants(float dt)
    {
        secondsWithoutContact += dt;
        if (secondsWithoutContact < ReengageAfterSeconds) return;

        secondsWithoutContact = 0f;
        RetargetContestants();
    }

    private void ResumeStalledAi(float dt)
    {
        // Contestants can still land hits while paused, so resume on a separate timer.
        secondsUntilStallResume -= dt;
        if (IsAiStalled) return;

        secondsWithoutContact = 0f;
        int retargeted = RetargetContestants();
        Logger.Information("[Tournament] AI retargeted: count={Count}, reason=resume", retargeted);
    }

    private int RetargetContestants()
    {
        int retargeted = 0;
        foreach (Agent agent in _currentTournamentAgents)
        {
            if (!IsActiveAi(agent)) continue;

            // Different tournament teams can share the same battle side.
            Vec3 position = agent.Position;
            Agent opponent = _currentTournamentAgents
                .Where(other => other.Team != agent.Team && other.IsActive())
                .OrderBy(other => other.Position.DistanceSquared(position))
                .FirstOrDefault();
            if (opponent == null) continue;

            AgentAiWaker.Wake(agent);
            agent.SetTargetAgent(opponent);
            retargeted++;
        }

        return retargeted;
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
        if (!shouldProcessAgentRemoval()) return;

        // Spectators fade out during a live match but have no participant for vanilla to score.
        if (!_currentTournamentAgents.Contains(affectedAgent)) return;
        secondsWithoutContact = 0f;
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
        affectorAgent = RiderOf(affectorAgent);

        // A blocked spectator throw also reaches OnScoreHit without going through RegisterBlow.
        if (IsContestantExchange(RiderOf(affectedAgent), affectorAgent))
            secondsWithoutContact = 0f;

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

    private static Agent RiderOf(Agent agent) => agent?.IsMount == true ? agent.RiderAgent ?? agent : agent;

    private bool IsContestantExchange(Agent target, Agent attacker)
    {
        return target?.IsActive() == true &&
            attacker?.IsActive() == true &&
            target.Team != attacker.Team &&
            _currentTournamentAgents.Contains(target) &&
            _currentTournamentAgents.Contains(attacker);
    }

    public override InquiryData OnEndMissionRequest(out bool canPlayerLeave)
    {
        canPlayerLeave = leaveAllowedProvider?.Invoke() ?? false;
        return null;
    }
}
