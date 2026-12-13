using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// #5218 diagnostics: logs other owners' agents this client holds but does not draw, and routed blows whose attacker is
/// missing, hidden or out of reach here, so a player's log shows whether enemies never spawned or spawned unseen.
/// </summary>
public interface IPuppetVisibilityDiagnostics
{
    /// <summary>[Game thread] Every few seconds, logs the other owners' agents that are hidden, removed or parked here.</summary>
    void Tick(float dt);

    /// <summary>[Game thread] Logs a routed blow on an own agent whose attacker is missing, hidden or out of reach here.</summary>
    void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile);
}

/// <inheritdoc cref="IPuppetVisibilityDiagnostics"/>
public class PuppetVisibilityDiagnostics : IPuppetVisibilityDiagnostics
{
    private static readonly ILogger Logger = LogManager.GetLogger<PuppetVisibilityDiagnostics>();

    internal const float SweepIntervalSeconds = 5f;
    // Spawn records still buffered this long after the local commit wait on something that never comes.
    internal const float StuckPendingSeconds = 10f;
    // Spear reach plus puppet interpolation lag; a melee blow from farther came from an attacker drawn somewhere else.
    internal const float MeleeReachMetres = 8f;
    // NavalTeamAgents.UnassignAgentAux parks agents 500 m up, and nothing in a battle stands this high.
    internal const float ParkedHeight = 400f;
    internal const float AttackerLogIntervalSeconds = 10f;
    private const int MaxSamples = 5;

    private readonly ICoopMissionComponent missionComponent;
    private readonly IBattleSession session;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly IPuppetSpawner puppetSpawner;
    private readonly Dictionary<Guid, float> attackerLoggedAt = new Dictionary<Guid, float>();
    private float elapsed;
    private float nextSweepAt = SweepIntervalSeconds;
    private float pendingSince = -1f;
    private bool reported;
    private string lastSummary;

    // Reads the registry, the session's own controller, the local commit and the spawner's backlog.
    public PuppetVisibilityDiagnostics(ICoopMissionComponent missionComponent, IBattleSession session,
        IBattleDeploymentCoordinator deployment, IPuppetSpawner puppetSpawner)
    {
        this.missionComponent = missionComponent;
        this.session = session;
        this.deployment = deployment;
        this.puppetSpawner = puppetSpawner;
    }

    public void Tick(float dt)
    {
        elapsed += Math.Max(0f, dt);
        if (elapsed < nextSweepAt) return;

        nextSweepAt = elapsed + SweepIntervalSeconds;
        Sweep();
    }

    // Collects the unseen agents and the stuck spawn records, and logs whenever that picture changes.
    private void Sweep()
    {
        var unseen = new List<(CoopAgentInfo Info, string Problem)>();
        var registry = missionComponent.AgentRegistry;
        foreach (var controllerId in registry.GetControllerIds())
        {
            if (session.IsOwn(controllerId)) continue;

            foreach (var info in registry.GetAgents(controllerId))
            {
                string problem = ProblemOf(info.Agent);
                if (problem != null) unseen.Add((info, problem));
            }
        }

        int stuckPending = StuckPendingCount();
        string summary = Summarize(unseen.Select(entry => (entry.Problem, TeamOf(entry.Info.Agent))), stuckPending);
        if (summary == lastSummary) return;

        lastSummary = summary;
        if (summary.Length == 0)
        {
            if (reported) Logger.Information("[PuppetVisibility] Every other owner's agent is drawn here again");
            return;
        }

        reported = true;
        Logger.Warning("[PuppetVisibility] Other owners' agents not drawn here: {Summary}; committed={Committed}; samples: {Samples}",
            summary, deployment.IsCommitted, string.Join("; ", unseen.Take(MaxSamples).Select(entry => Describe(entry.Info, entry.Problem))));
    }

    // Buffered spawn records count once they outlast the local commit by StuckPendingSeconds; before it, crew waits for hulls.
    private int StuckPendingCount()
    {
        int pending = puppetSpawner.PendingPuppetCount;
        if (pending == 0 || !deployment.IsCommitted)
        {
            pendingSince = -1f;
            return 0;
        }

        if (pendingSince < 0f) pendingSince = elapsed;
        return elapsed - pendingSince >= StuckPendingSeconds ? pending : 0;
    }

    /// <summary>Counts per problem and team, e.g. "hidden=3 [EnemyTeam:3] stuckSpawnRecords=2"; empty when nothing is wrong.</summary>
    internal static string Summarize(IEnumerable<(string Problem, string Team)> unseen, int stuckPending)
    {
        var parts = unseen
            .GroupBy(entry => entry.Problem)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key}={group.Count()} [" + string.Join(", ", group
                .GroupBy(entry => entry.Team)
                .OrderBy(team => team.Key, StringComparer.Ordinal)
                .Select(team => $"{team.Key}:{team.Count()}")) + "]")
            .ToList();
        if (stuckPending > 0) parts.Add($"stuckSpawnRecords={stuckPending}");
        return string.Join(" ", parts);
    }

    public void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile)
    {
        string problem = attacker == null ? "missing" : ProblemOf(attacker);
        float distance = problem == null || problem == "hidden" || problem == "parked"
            ? attacker.Position.Distance(victim.Position)
            : -1f;
        if (problem == null && !isMissile && distance > MeleeReachMetres) problem = "out_of_reach";
        if (problem == null) return;
        if (attackerLoggedAt.TryGetValue(attackerId, out float last) && elapsed - last < AttackerLogIntervalSeconds) return;

        attackerLoggedAt[attackerId] = elapsed;
        Logger.Warning("[PuppetVisibility] Own agent {VictimIndex} at {VictimPosition} took a routed {Kind} blow from {AttackerId}, " +
            "which is {Problem} here: {Attacker}, distance {Distance:0.0} m",
            victim.Index, victim.Position, isMissile ? "missile" : "melee", attackerId, problem,
            attacker == null ? "no local agent" : DescribeAgent(attacker), distance);
    }

    // Why another owner's agent is not drawn here, or null when it is: natively deleted or removed while still registered, hidden
    // by a native deployment or crew step (render check or visuals off), or parked above the battle.
    private static string ProblemOf(Agent agent)
    {
        if (!IsNativeAlive(agent)) return "deleted";
        if (!agent.IsActive()) return "removed";
        if (!agent.IsHuman) return null;
        if (!agent.GetRenderCheckEnabled() || IsVisualsHidden(agent)) return "hidden";
        return agent.Position.z > ParkedHeight ? "parked" : null;
    }

    // Reads the cached visuals without the AgentVisuals getter, which hydrates the weak-reference cache; none built yet is not hidden.
    private static bool IsVisualsHidden(Agent agent) =>
        agent._visualsWeakRef != null && agent._visualsWeakRef.TryGetTarget(out var visuals) && visuals != null
            && visuals.Pointer != UIntPtr.Zero && visuals.IsValid() && !visuals.GetVisible();

    // Native reads are only safe while the agent still belongs to the running mission.
    private static bool IsNativeAlive(Agent agent) => agent != null && agent.Mission != null && agent.Mission == Mission.Current;

    private static string TeamOf(Agent agent) =>
        !IsNativeAlive(agent) || agent.Team == null ? "noTeam" : agent.Team.TeamSide.ToString();

    private static string Describe(CoopAgentInfo info, string problem) =>
        $"{info.AgentId} of {info.CurrentAuthority} {problem} " + (info.Agent == null ? "(no agent)" : DescribeAgent(info.Agent));

    // Index, team, state, position and both visibility switches of a native agent.
    private static string DescribeAgent(Agent agent)
    {
        if (!IsNativeAlive(agent)) return $"(index {agent.Index}, deleted)";
        if (!agent.IsActive()) return $"(index {agent.Index}, {TeamOf(agent)}, state {agent.State})";

        return $"(index {agent.Index}, {TeamOf(agent)}, at {agent.Position}, renderCheck {agent.GetRenderCheckEnabled()}, " +
            $"visualsHidden {IsVisualsHidden(agent)})";
    }
}
