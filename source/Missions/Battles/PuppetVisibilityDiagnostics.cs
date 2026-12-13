using Common.Logging;
using GameInterface.Services.MapEvents;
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
    /// <summary>[Game thread] Every few seconds, logs the other owners' agents not drawn here and the spawn records stuck in the buffer.</summary>
    void Tick(float dt);

    /// <summary>[Game thread] After a routed blow landed on an own agent, logs its attacker if it is missing, hidden or out of reach here.</summary>
    void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile);
}

/// <inheritdoc cref="IPuppetVisibilityDiagnostics"/>
public class PuppetVisibilityDiagnostics : IPuppetVisibilityDiagnostics
{
    private static readonly ILogger Logger = LogManager.GetLogger<PuppetVisibilityDiagnostics>();

    /// <summary>Why another owner's agent, or a routed blow's attacker, is not where this client draws it.</summary>
    internal enum Problem { None, Deleted, Removed, Hidden, Parked, Missing, OutOfReach }

    private const float SweepIntervalSeconds = 5f;
    // Spawn records still buffered this long after the local commit wait on something that never comes.
    private const float StuckPendingSeconds = 10f;
    // Spear reach plus puppet interpolation lag; a melee blow from farther came from an attacker drawn somewhere else.
    private const float MeleeReachMetres = 8f;
    // NavalTeamAgents.UnassignAgentAux parks agents 500 m up, and nothing in a battle stands this high.
    private const float ParkedHeight = 400f;
    private const float AttackerLogIntervalSeconds = 10f;
    private const int MaxSamples = 5;

    private readonly ICoopMissionComponent missionComponent;
    private readonly IBattleSession session;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly IPuppetSpawner puppetSpawner;
    private readonly IBattleAgentBudget agentBudget;
    private readonly Dictionary<Guid, float> attackerLoggedAt = new Dictionary<Guid, float>();
    private float elapsed;
    private float nextSweepAt = SweepIntervalSeconds;
    private float pendingSince = -1f;
    private bool reported;
    private string lastSummary = "";

    // Reads the registry, the session's own controller, the local commit, the spawner's backlog and the render budget.
    public PuppetVisibilityDiagnostics(ICoopMissionComponent missionComponent, IBattleSession session,
        IBattleDeploymentCoordinator deployment, IPuppetSpawner puppetSpawner, IBattleAgentBudget agentBudget)
    {
        this.missionComponent = missionComponent;
        this.session = session;
        this.deployment = deployment;
        this.puppetSpawner = puppetSpawner;
        this.agentBudget = agentBudget;
    }

    public void Tick(float dt)
    {
        elapsed += dt;
        if (elapsed < nextSweepAt) return;

        nextSweepAt = elapsed + SweepIntervalSeconds;
        Sweep();
    }

    // Collects the agents not drawn here and the stuck spawn records, and logs whenever that picture changes.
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

    // Buffered spawn records count once they outlast the local commit by StuckPendingSeconds. Before the commit crew waits for
    // its hull, and at the render cap the spawner defers records on purpose (BR-110), so neither counts.
    private int StuckPendingCount()
    {
        int pending = puppetSpawner.PendingPuppetCount;
        bool atRenderCap = agentBudget.RemainingCapacity(agentBudget.CountLiveAgents(Mission.Current)) == 0;
        if (pending == 0 || !deployment.IsCommitted || atRenderCap)
        {
            pendingSince = -1f;
            return 0;
        }

        if (pendingSince < 0f) pendingSince = elapsed;
        return elapsed - pendingSince >= StuckPendingSeconds ? pending : 0;
    }

    // Counts per problem and team, e.g. "Hidden=3 [EnemyTeam:3] stuckSpawnRecords=2"; empty when nothing is wrong.
    private static string Summarize(IEnumerable<(Problem Problem, string Team)> unseen, int stuckPending)
    {
        var parts = unseen
            .GroupBy(entry => entry.Problem)
            .OrderBy(group => group.Key)
            .Select(group => $"{group.Key}={group.Count()} [{TeamCounts(group.Select(entry => entry.Team))}]")
            .ToList();
        if (stuckPending > 0) parts.Add($"stuckSpawnRecords={stuckPending}");
        return string.Join(" ", parts);
    }

    // "EnemyTeam:3, PlayerAllyTeam:1" for the teams of one problem's agents.
    private static string TeamCounts(IEnumerable<string> teams) =>
        string.Join(", ", teams.GroupBy(team => team).OrderBy(team => team.Key, StringComparer.Ordinal)
            .Select(team => $"{team.Key}:{team.Count()}"));

    public void CheckRoutedAttacker(Guid attackerId, Agent attacker, Agent victim, bool isMissile)
    {
        var attackerProblem = attacker == null ? Problem.Missing : ProblemOf(attacker);
        bool positionsReadable = attacker != null && IsActiveHere(attacker) && IsNativeAlive(victim);
        float? distance = positionsReadable ? attacker.Position.Distance(victim.Position) : (float?)null;
        var problem = RoutedProblem(attackerProblem, isMissile, distance);
        if (problem == Problem.None) return;
        if (attackerLoggedAt.TryGetValue(attackerId, out float last) && elapsed - last < AttackerLogIntervalSeconds) return;

        attackerLoggedAt[attackerId] = elapsed;
        Logger.Warning("[PuppetVisibility] Own agent {VictimIndex} took a routed {Kind} blow from {AttackerId}, which is {Problem} " +
            "here: {Attacker}, distance {Distance}",
            victim.Index, isMissile ? "missile" : "melee", attackerId, problem,
            attacker == null ? "no local agent" : DescribeAgent(attacker), distance?.ToString("0.0") ?? "unknown");
    }

    /// <summary>
    /// The problem a routed blow's attacker shows: its own, except that a missile's shooter may die while it flies, and a melee
    /// attacker past reach is drawn somewhere other than where it struck.
    /// </summary>
    internal static Problem RoutedProblem(Problem attackerProblem, bool isMissile, float? distance)
    {
        if (isMissile && (attackerProblem == Problem.Removed || attackerProblem == Problem.Deleted)) return Problem.None;
        if (attackerProblem != Problem.None) return attackerProblem;
        if (!isMissile && distance > MeleeReachMetres) return Problem.OutOfReach;
        return Problem.None;
    }

    // Reads what Classify needs off the native agent, touching it only while it belongs to the running mission.
    private static Problem ProblemOf(Agent agent)
    {
        bool nativeAlive = IsNativeAlive(agent);
        bool active = nativeAlive && agent.IsActive();
        bool judged = active && agent.IsHuman;
        return Classify(nativeAlive, active, judged, !judged || IsDrawn(agent), judged ? agent.Position.z : 0f);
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

    // Both switches vanilla turns off to hide an agent: the render check and the cached visuals' visibility.
    private static bool IsDrawn(Agent agent) => agent.GetRenderCheckEnabled() && !IsVisualsHidden(agent);

    // Reads the cached visuals without the AgentVisuals getter, which hydrates the weak-reference cache; none built yet is not hidden.
    private static bool IsVisualsHidden(Agent agent) =>
        agent._visualsWeakRef != null && agent._visualsWeakRef.TryGetTarget(out var visuals) && visuals != null
            && visuals.Pointer != UIntPtr.Zero && visuals.IsValid() && !visuals.GetVisible();

    // Native reads are only safe while the agent still belongs to the running mission.
    private static bool IsNativeAlive(Agent agent) => agent != null && agent.Mission != null && agent.Mission == Mission.Current;

    private static bool IsActiveHere(Agent agent) => IsNativeAlive(agent) && agent.IsActive();

    private static string TeamOf(Agent agent) => IsNativeAlive(agent) && agent.Team != null ? agent.Team.TeamSide.ToString() : "noTeam";

    private static string Describe(CoopAgentInfo info, Problem problem) =>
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
