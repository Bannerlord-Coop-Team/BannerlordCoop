using Common.Logging;
using Missions.Agents.Extensions;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// #5218 diagnostics: logs other owners' agents this client holds but does not draw, spawn records that never spawn, and routed
/// blows whose attacker is missing, hidden or out of reach here, so a player's log shows whether enemies never spawned or spawned unseen.
/// </summary>
public interface IPuppetVisibilityDiagnostics
{
    /// <summary>[Game thread] Every few seconds, logs the other owners' agents not drawn here and the stalled spawn records.</summary>
    void Tick(float dt);

    /// <summary>[Game thread] After a routed blow landed on an own agent, logs its attacker if missing, hidden or out of reach here.</summary>
    void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile);
}

/// <inheritdoc cref="IPuppetVisibilityDiagnostics"/>
public class PuppetVisibilityDiagnostics : IPuppetVisibilityDiagnostics
{
    private static readonly ILogger Logger = LogManager.GetLogger<PuppetVisibilityDiagnostics>();

    /// <summary>Why another owner's agent, or a routed blow's attacker, is not where this client draws it.</summary>
    internal enum Problem { None, Deleted, Removed, Hidden, Parked, Missing, OutOfReach }

    private const float SweepIntervalSeconds = 5f;
    // Spawn records stalled this long after the local commit wait on something that never comes.
    private const float StalledSeconds = 10f;
    // Spear reach plus puppet interpolation lag; a melee blow from farther came from an attacker drawn somewhere else.
    private const float MeleeReachMetres = 8f;
    // NavalTeamAgents.UnassignAgentAux and NavalShipEngine.ParkingHeight park agents 500 m up; nothing in a battle stands this high.
    private const float ParkedHeight = 400f;
    private const float AttackerLogIntervalSeconds = 10f;
    private const int MaxSamples = 5;

    private readonly ICoopMissionComponent missionComponent;
    private readonly IBattleSession session;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly IPuppetSpawner puppetSpawner;
    private readonly Dictionary<Guid, float> attackerLoggedAt = new Dictionary<Guid, float>();
    private float elapsed;
    private float nextSweepAt = SweepIntervalSeconds;
    private float stalledSince = -1f;
    private string lastSummary = "";

    // Reads the registry, the session's own controller, the local commit and the spawner's stalled backlog.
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
        elapsed += dt;
        if (elapsed < nextSweepAt) return;

        nextSweepAt = elapsed + SweepIntervalSeconds;
        Sweep();
    }

    // Collects the agents not drawn here and the stalled spawn records, and logs whenever that picture changes.
    private void Sweep()
    {
        var unseen = new List<(CoopAgentInfo Info, Problem Problem)>();
        var registry = missionComponent.AgentRegistry;
        foreach (var controllerId in registry.GetControllerIds())
        {
            if (session.IsOwn(controllerId)) continue;

            foreach (var info in registry.GetAgents(controllerId))
            {
                var problem = ProblemOf(info.Agent);
                if (problem != Problem.None) unseen.Add((info, problem));
            }
        }

        int stalledRecords = StalledRecords(puppetSpawner.StalledPuppetCount, deployment.IsCommitted, elapsed, ref stalledSince);
        string summary = Summarize(unseen.Select(entry => (entry.Problem, TeamOf(entry.Info.Agent))), stalledRecords);
        if (summary == lastSummary) return;

        lastSummary = summary;
        if (summary.Length == 0)
        {
            Logger.Information("[PuppetVisibility] Every other owner's agent is spawned and drawn here again");
            return;
        }

        string samples = string.Join("; ", unseen.Take(MaxSamples).Select(entry => Describe(entry.Info, entry.Problem)));
        Logger.Warning("[PuppetVisibility] Other owners' agents not spawned or not drawn here: {Summary}; committed={Committed}; " +
            "samples: {Samples}", summary, deployment.IsCommitted, samples);
    }

    /// <summary>
    /// The spawner's stalled records once they have stayed non-empty for StalledSeconds after the local commit, else 0; before the
    /// commit, crew still waits for hulls that spawn only after this client's deployment. <paramref name="since"/> is -1 when idle.
    /// </summary>
    internal static int StalledRecords(int stalled, bool committed, float now, ref float since)
    {
        if (stalled == 0 || !committed)
        {
            since = -1f;
            return 0;
        }

        if (since < 0f) since = now;
        return now - since >= StalledSeconds ? stalled : 0;
    }

    /// <summary>Counts per problem and team, e.g. "Hidden=3 [EnemyTeam:3] stalledSpawnRecords=2"; empty when nothing is wrong.</summary>
    internal static string Summarize(IEnumerable<(Problem Problem, string Team)> unseen, int stalledRecords)
    {
        var parts = unseen
            .GroupBy(entry => entry.Problem)
            .OrderBy(group => group.Key)
            .Select(group => $"{group.Key}={group.Count()} [{TeamCounts(group.Select(entry => entry.Team))}]")
            .ToList();
        if (stalledRecords > 0) parts.Add($"stalledSpawnRecords={stalledRecords}");
        return string.Join(" ", parts);
    }

    /// <summary>"EnemyTeam:3, PlayerAllyTeam:1" for the teams of one problem's agents.</summary>
    internal static string TeamCounts(IEnumerable<string> teams) =>
        string.Join(", ", teams.GroupBy(team => team).OrderBy(team => team.Key, StringComparer.Ordinal)
            .Select(team => $"{team.Key}:{team.Count()}"));

    public void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile)
    {
        var attackerProblem = attacker == null ? Problem.Missing : ProblemOf(attacker);
        float? distance = null;
        if (IsNativeAlive(attacker) && attacker.IsActive() && IsNativeAlive(victim))
            distance = attacker.Position.Distance(victim.Position);

        var problem = RoutedProblem(attackerProblem, isMissile, distance);
        if (problem == Problem.None || !ShouldLogAttacker(attackerId)) return;

        Logger.Warning("[PuppetVisibility] Own agent {VictimIndex} took a routed {Kind} blow from {AttackerId}, which is {Problem} " +
            "here: {Attacker}, distance {Distance}",
            victim.Index, isMissile ? "missile" : "melee", attackerId, problem, DescribeAgent(attacker),
            distance?.ToString("0.0") ?? "unknown");
    }

    /// <summary>Whether this attacker's routed-blow warning is due: at most one every AttackerLogIntervalSeconds per attacker.</summary>
    internal bool ShouldLogAttacker(Guid attackerId)
    {
        if (attackerLoggedAt.TryGetValue(attackerId, out float last) && elapsed - last < AttackerLogIntervalSeconds) return false;

        attackerLoggedAt[attackerId] = elapsed;
        return true;
    }

    /// <summary>
    /// The problem a routed blow's attacker shows: its own, except that a missile's shooter may die while it flies, and a melee
    /// attacker past reach is drawn somewhere other than where it struck.
    /// </summary>
    internal static Problem RoutedProblem(Problem attackerProblem, bool isMissile, float? distance)
    {
        if (isMissile && (attackerProblem == Problem.Removed || attackerProblem == Problem.Deleted)) return Problem.None;
        if (attackerProblem != Problem.None) return attackerProblem;
        if (!isMissile && distance is float metres && metres > MeleeReachMetres) return Problem.OutOfReach;
        return Problem.None;
    }

    // Reads what Classify needs off the native agent, touching it only while it belongs to the running mission.
    private static Problem ProblemOf(Agent agent)
    {
        bool nativeAlive = IsNativeAlive(agent);
        bool active = nativeAlive && agent.IsActive();
        bool isHuman = active && agent.IsHuman;
        bool drawn = !isHuman || IsDrawn(agent);
        float height = isHuman ? agent.Position.z : 0f;
        return Classify(nativeAlive, active, isHuman, drawn, height);
    }

    /// <summary>
    /// Why another owner's agent is not drawn here: deleted natively or removed while still registered, hidden by a native
    /// deployment or crew step, or parked above the battle. Only humans are judged: vanilla hides a mount with its rider.
    /// </summary>
    internal static Problem Classify(bool nativeAlive, bool active, bool isHuman, bool drawn, float height)
    {
        if (!nativeAlive) return Problem.Deleted;
        if (!active) return Problem.Removed;
        if (!isHuman) return Problem.None;
        if (!drawn) return Problem.Hidden;
        return height > ParkedHeight ? Problem.Parked : Problem.None;
    }

    // Both switches vanilla turns off to hide an agent, the render check and the cached visuals' visibility; unknown visuals
    // count as drawn.
    private static bool IsDrawn(Agent agent) => agent.GetRenderCheckEnabled() && agent.CachedVisualsVisible() is not false;

    // Native reads are only safe while the agent still belongs to the running mission.
    private static bool IsNativeAlive(Agent agent) => agent != null && agent.Mission != null && agent.Mission == Mission.Current;

    private static string TeamOf(Agent agent) => IsNativeAlive(agent) && agent.Team != null ? agent.Team.TeamSide.ToString() : "noTeam";

    private static string Describe(CoopAgentInfo info, Problem problem) =>
        $"{info.AgentId} of {info.CurrentAuthority} {problem} {DescribeAgent(info.Agent)}";

    // Index, team, state, position and both visibility switches of a native agent.
    private static string DescribeAgent(Agent agent)
    {
        if (agent == null) return "(no local agent)";
        if (!IsNativeAlive(agent)) return $"(index {agent.Index}, deleted)";
        if (!agent.IsActive()) return $"(index {agent.Index}, {TeamOf(agent)}, state {agent.State})";

        return $"(index {agent.Index}, {TeamOf(agent)}, at {agent.Position}, renderCheck {agent.GetRenderCheckEnabled()}, " +
            $"visualsVisible {agent.CachedVisualsVisible()?.ToString() ?? "unknown"})";
    }
}
