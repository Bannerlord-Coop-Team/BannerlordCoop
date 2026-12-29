using System.Collections.Generic;
using System.Reflection;
using System;
using System.Runtime.CompilerServices;
using Common.Util;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Environment.MockEngine;

/// <summary>
/// Per-client headless mirror of <see cref="Mission"/>. Holds a skip-constructor Mission "shell" (what
/// <c>Mission.Current</c> returns while this client is active, under the <see cref="MissionEngineFixture"/>
/// shims) plus the mirrored agent collection. The coop battle controllers call the real engine
/// (<c>Mission.Current.SpawnAgent</c>, <c>agent.Health</c>, …); the shims route those onto this object.
/// </summary>
public sealed class MockMission
{
    private static readonly ConditionalWeakTable<Mission, MockMission> ByShell = new();

    /// <summary>The skip-constructor <see cref="Mission"/> that <c>Mission.Current</c> returns for this client.</summary>
    public Mission Shell { get; }

    public Agent MainAgent { get; set; }
    public bool TrackInitialPlayerAgent { get; set; }
    public Agent InitialPlayerAgent { get; private set; }
    public int InitialPlayerBuildCount { get; private set; }
    public PartyBase MainParty { get; set; }
    public float DamageToPlayerMultiplier { get; set; } = 1f;
    /// <summary>What <c>Mission.CurrentTime</c> returns for this shell.</summary>
    public float CurrentTime { get; set; }
    public bool EndMissionCalled { get; set; }
    public Agent NearbyAgent { get; set; }
    public int AgentFleeingCalls { get; set; }
    public Agent LastFleeingAgent { get; set; }
    public Formation LastFleeingFormation { get; set; }
    private bool deploymentInProgress;
    public bool DeploymentInProgress
    {
        get => deploymentInProgress;
        set
        {
            deploymentInProgress = value;
            SetBehaviorPresent(DeploymentController, value);
        }
    }
    public Blow LastRegisteredBlow { get; set; }
    public Action<Agent, Blow> RegisteredBlow { get; set; } = (_, _) => { };
    public float ShootDifficulty { get; set; } = 7.5f;
    public DeploymentMissionController DeploymentController { get; }
        = ObjectHelper.SkipConstructor<BattleDeploymentMissionController>();
    private bool locationPopulationBoundaryEnabled;
    public bool LocationPopulationBoundaryEnabled
    {
        get => locationPopulationBoundaryEnabled;
        set
        {
            locationPopulationBoundaryEnabled = value;
            SetBehaviorPresent(LocationAgentHandler, value);
        }
    }
    public MissionAgentHandler LocationAgentHandler { get; }
        = ObjectHelper.SkipConstructor<MissionAgentHandler>();
    public Action? NativeLocationPopulation { get; set; }
    public int NativeLocationPopulationCalls { get; set; }
    public int NativeLocationAnimalPopulationCalls { get; set; }

    /// <summary>Per-side teams, returned by the <c>Mission.AttackerTeam</c>/<c>DefenderTeam</c> shims so the
    /// reinforcement spawn (which resolves the team by side) can field troops into them headless.</summary>
    public MockTeam AttackerTeam { get; } = new MockTeam(BattleSideEnum.Attacker);
    public MockTeam DefenderTeam { get; } = new MockTeam(BattleSideEnum.Defender);
    public MockTeam AttackerAllyTeam => attackerAllyTeam;
    public MockTeam DefenderAllyTeam => defenderAllyTeam;
    public Mission.TeamCollection Teams { get; }

    /// <summary>The local player's team, returned by the <c>Mission.PlayerTeam</c> shim (the non-host retreat
    /// despawn filters by its side). Null until a test assigns one of the side teams.</summary>
    public MockTeam PlayerTeam { get; set; }

    private readonly Dictionary<int, Agent> agentsByIndex = new();
    private int nextIndex;
    private MockTeam attackerAllyTeam;
    private MockTeam defenderAllyTeam;

    // Mirror of Mission._missilesDictionary keys. Mission.OnAgentHit indexes that dictionary for missile blows
    // (the lookup that threw KeyNotFound when an unsynced projectile's index was applied on the owner). The
    // RegisterBlow shim models that lookup against this set so the harness reproduces / guards that bug class.
    private readonly HashSet<int> missiles = new();

    public IReadOnlyCollection<Agent> Agents => agentsByIndex.Values;

    public void RegisterMissile(int index, Agent shooter, MissionWeapon weapon)
    {
        Shell._missilesDictionary ??= new Dictionary<int, Mission.Missile>();
        Shell._missilesDictionary[index] =
            new Mission.Missile(Shell, index, null, shooter, weapon, null);
        missiles.Add(index);
    }

    public void RemoveMissile(int index)
    {
        Shell._missilesDictionary?.Remove(index);
        missiles.Remove(index);
    }

    public bool HasMissile(int index) => missiles.Contains(index);

    public MockMission()
    {
        Shell = ObjectHelper.SkipConstructor<Mission>();
        typeof(Mission).GetField("<MissionBehaviors>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(Shell, new List<MissionBehavior>());
        typeof(Mission).GetField("<MissionLogics>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(Shell, new List<MissionLogic>());
        Teams = new Mission.TeamCollection(Shell);
        ByShell.AddOrUpdate(Shell, this);
    }

    // Keep the real generic lookup; patching one closed reference type aliases the other lookups.
    private void SetBehaviorPresent(MissionBehavior behavior, bool present)
    {
        var behaviors = Shell.MissionBehaviors;
        behaviors.Remove(behavior);
        if (present) behaviors.Add(behavior);
    }

    public Team AddTeam(BattleSideEnum side)
    {
        if (side == BattleSideEnum.Attacker)
            return AddTeam(AttackerTeam, ref attackerAllyTeam);
        if (side == BattleSideEnum.Defender)
            return AddTeam(DefenderTeam, ref defenderAllyTeam);
        return null;
    }

    private Team AddTeam(MockTeam mainTeam, ref MockTeam allyTeam)
    {
        var team = mainTeam;
        if (Teams.Contains(mainTeam.Shell))
        {
            allyTeam ??= new MockTeam(mainTeam.Side);
            team = allyTeam;
        }
        if (!Teams.Contains(team.Shell))
            ((List<Team>)Teams).Add(team.Shell);
        return team.Shell;
    }

    /// <summary>Resolve the mock that owns a given Mission shell (used by the Mission member shims).</summary>
    public static bool ForShell(Mission shell, out MockMission mock) => ByShell.TryGetValue(shell, out mock);

    /// <summary>While true, each <see cref="SpawnAgent"/> also mints a linked horse — models the engine
    /// spawning a cavalry rider's mount implicitly (from its equipment) inside the same SpawnAgent call. A build with
    /// NoHorses gets no horse, as the engine clears the horse slots of its spawn equipment.</summary>
    public bool SpawnMounted { get; set; }

    /// <summary>While true, mirrors the engine's clone of overridden equipment inside SpawnAgent.</summary>
    public bool CloneSpawnEquipmentOnSpawn { get; set; }

    public bool DismountRiderOnNextBlow { get; set; }

    /// <summary>While true, <see cref="Mission.SpawnTroop"/> spawns the troop on its side's team instead of reading
    /// a spawn frame from the scene.</summary>
    public bool SpawnTroopsOnTeams { get; set; }

    /// <summary>Headless replacement for <see cref="Mission.SpawnAgent"/>: mints a skip-ctor agent, mirrors the
    /// build data, assigns a mission-local index, and tracks it.</summary>
    public Agent SpawnAgent(AgentBuildData buildData)
    {
        Equipment spawnEquipment = CloneSpawnEquipmentOnSpawn
            ? buildData.AgentOverridenSpawnEquipment?.Clone()
            : buildData.AgentOverridenSpawnEquipment;
        var agent = ObjectHelper.SkipConstructor<Agent>();
        var mirror = new MirrorAgent
        {
            Index = nextIndex++,
            Controller = buildData.AgentController,
            Character = buildData.AgentCharacter,
            Team = buildData.AgentTeam,
            Position = buildData.AgentInitialPosition ?? default,
            MovementDirection = buildData.AgentInitialDirection ?? default,
            Origin = buildData.AgentOrigin,
            SpawnEquipment = spawnEquipment,
            BodyProperties = buildData.BodyPropertiesOverriden ? buildData.AgentBodyProperties : default,
            ClothingColor1 = buildData.AgentClothingColor1,
            ClothingColor2 = buildData.AgentClothingColor2,
            Mission = Shell,
        };
        AgentMirror.Bind(agent, mirror);
        agentsByIndex[mirror.Index] = agent;
        // Model Mission.BuildAgent assigning the initial field only after a Player build.
        if (TrackInitialPlayerAgent && buildData.AgentController == AgentControllerType.Player)
        {
            InitialPlayerAgent = agent;
            InitialPlayerBuildCount++;
        }
        if (SpawnMounted && !buildData.AgentNoHorses) SpawnMount(agent);
        return agent;
    }

    /// <summary>Mints a horse agent, optionally seated under <paramref name="rider"/>. Like the engine's
    /// implicit cavalry mounts it has NO character (<c>Agent.Character</c> null) and Controller None.</summary>
    public Agent SpawnMount(Agent rider = null)
    {
        var horse = ObjectHelper.SkipConstructor<Agent>();
        var mirror = new MirrorAgent
        {
            Index = nextIndex++,
            Controller = AgentControllerType.None,
            IsMount = true,
            Mission = Shell,
        };
        AgentMirror.Bind(horse, mirror);
        agentsByIndex[mirror.Index] = horse;

        if (rider != null && AgentMirror.TryGet(rider, out var riderMirror))
        {
            riderMirror.MountAgent = horse;
            mirror.RiderAgent = rider;
            mirror.Position = riderMirror.Position;
        }
        return horse;
    }

    public Agent FindAgentWithIndex(int index) => agentsByIndex.TryGetValue(index, out var a) ? a : null;

    public void DeleteAgent(Agent agent)
    {
        if (AgentMirror.TryGet(agent, out var mirror))
            agentsByIndex.Remove(mirror.Index);
    }
}
