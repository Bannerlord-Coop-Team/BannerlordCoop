using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Common.Util;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Environment.MockEngine;

/// <summary>
/// Headless mirror of a <see cref="Team"/> and its per-class <see cref="Formation"/>s. Backs the
/// <c>Team.GetFormation</c> / <c>Formation.SetControlledByAI</c> / <c>Formation.SetMovementOrder</c> shims so
/// the adoption path (<c>ConvertPuppetToHostAi</c> + the Charge order issued on host migration) can run and be
/// asserted. Created by tests; shells are skip-constructor engine objects bound to the mock via side-tables.
/// </summary>
public sealed class MockTeam
{
    private static readonly ConditionalWeakTable<Team, MockTeam> ByShell = new();
    private static readonly ConditionalWeakTable<TeamQuerySystem, MockTeam> ByQuerySystem = new();
    private static readonly AccessTools.FieldRef<Team, BattleSideEnum> TeamSide =
        AccessTools.FieldRefAccess<Team, BattleSideEnum>("<Side>k__BackingField");

    public Team Shell { get; }
    public BattleSideEnum Side { get; }
    /// <summary>How many times <c>Team.ResetTactic</c> ran, the NPC release resets the enemy team's tactic.</summary>
    public int ResetTacticCalls { get; set; }
    public TeamQuerySystem QuerySystem { get; } = ObjectHelper.SkipConstructor<TeamQuerySystem>();

    private readonly Dictionary<FormationClass, MockFormation> formations = new();

    public MockTeam(BattleSideEnum side)
    {
        Side = side;
        Shell = ObjectHelper.SkipConstructor<Team>();
        // A skip-constructor shell would otherwise report side 0, which is Defender.
        TeamSide(Shell) = side;
        ByShell.AddOrUpdate(Shell, this);
        ByQuerySystem.AddOrUpdate(QuerySystem, this);
    }

    public static bool ForShell(Team shell, out MockTeam team) => ByShell.TryGetValue(shell, out team);

    public static bool OwnsQuerySystem(TeamQuerySystem querySystem) => ByQuerySystem.TryGetValue(querySystem, out _);

    public MBList<Formation> Formations => new(formations.Values.Select(f => f.Shell));

    public MockFormation GetFormation(FormationClass formationClass)
    {
        if (!formations.TryGetValue(formationClass, out var f))
        {
            f = new MockFormation(this, formationClass);
            formations[formationClass] = f;
        }
        return f;
    }
}

/// <summary>Headless mirror of a <see cref="Formation"/>: records the AI-control flag, the movement order it was
/// given, and its member agents — the state a migration/adoption test asserts.</summary>
public sealed class MockFormation
{
    private static readonly ConditionalWeakTable<Formation, MockFormation> ByShell = new();
    private static readonly FieldInfo FormationIndexField = AccessTools.Field(typeof(Formation), nameof(Formation.FormationIndex));

    public Formation Shell { get; }
    public MockTeam Team { get; }
    public FormationClass FormationClass { get; }
    public bool IsAIControlled { get => Shell.IsAIControlled; set => Shell.IsAIControlled = value; }
    /// <summary>Whether <c>SetMovementOrder</c> was issued at all (the migration fix issues one; the live bug was
    /// that none was).</summary>
    public bool MovementOrderSet { get; set; }
    /// <summary>The order <c>SetMovementOrder</c> was given. Build a MovementOrder only inside a mock mission: its type
    /// initializer reads Mission.Current and fails for good outside one.</summary>
    public MovementOrder.MovementOrderEnum Order { get; set; } = MovementOrder.MovementOrderEnum.Invalid;

    private readonly List<Agent> units = new();
    public int CountOfUnits => units.Count;

    public MockFormation(MockTeam team, FormationClass formationClass)
    {
        Team = team;
        FormationClass = formationClass;
        Shell = ObjectHelper.SkipConstructor<Formation>();
        // The skipped constructor sets this readonly field, which spawn records carry as the agent's formation.
        FormationIndexField.SetValue(Shell, formationClass);
        ByShell.AddOrUpdate(Shell, this);
    }

    public static bool ForShell(Formation shell, out MockFormation formation) => ByShell.TryGetValue(shell, out formation);

    public void AddUnit(Agent agent) => units.Add(agent);
    public IReadOnlyList<Agent> Units => units;
}
