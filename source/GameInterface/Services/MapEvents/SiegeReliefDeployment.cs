using GameInterface.Services.MapEvents.TroopSupply;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents;

/// <summary>Places relief parties before the engine creates their agents and keeps their frames through deployment.</summary>
public sealed class SiegeReliefDeployment : MissionLogic
{
    private static readonly float[] DefenderOffsets = { 95f, -95f, 130f, -130f, 75f, -75f };
    private static readonly float[] AttackerOffsets = { 0f };
    private const float CampClearanceSquared = 60f * 60f;
    private const float SafeDistanceSquared = 25f * 25f;
    private const float TroopSpacing = 1.6f;
    private const int Rows = 24;
    private const int ColumnsEachSide = 12;
    private const int MinimumPositions = 25;

    private readonly CoopTroopSupplier defenders;
    private readonly CoopTroopSupplier attackers;
    private readonly CoopTroopSupplier player;
    private readonly bool lateJoin;
    private readonly Func<IEnumerable<Vec2>> pendingAttackers;
    private readonly Dictionary<BattleSideEnum, Queue<Vec3>> positions = new();
    private readonly Dictionary<Agent, Vec3> deployment = new();
    private Vec2 direction;
    private float lastFlankCheck = -1f;

    public bool HasPlayerReserve => player.PlayerDeploysOutside.HasValue;
    public bool EnterOutside => player.PlayerDeploysOutside == true;
    public bool RequiresDefenderFlank => defenders.RequiresExterior;
    internal bool ShouldReportRefusal => player.PlayerDeploysOutside ?? lateJoin;

    public SiegeReliefDeployment(CoopTroopSupplier defenderSupplier, CoopTroopSupplier attackerSupplier,
        BattleSideEnum playerSide, bool isLateJoin, Func<IEnumerable<Vec2>> pendingAttackers)
    {
        defenders = defenderSupplier;
        attackers = attackerSupplier;
        player = playerSide == BattleSideEnum.Attacker ? attackers : defenders;
        lateJoin = isLateJoin;
        this.pendingAttackers = pendingAttackers ?? throw new ArgumentNullException(nameof(pendingAttackers));
    }

    /// <summary>SetupTeams can spawn the whole party synchronously. Resolve safe ground before it starts.</summary>
    public bool TryPrepare()
    {
        return (!defenders.RequiresExterior || TryPrepare(BattleSideEnum.Defender)) &&
            (!attackers.RequiresExterior || TryPrepare(BattleSideEnum.Attacker));
    }

    private bool TryPrepare(BattleSideEnum side, bool allowOccupiedFlank = false)
    {
        positions.TryGetValue(side, out var previous);
        bool defender = side == BattleSideEnum.Defender;
        // One clearance check per reinforcement wave in this tick, not one per soldier.
        if (previous != null && (!defender || lastFlankCheck == Mission.CurrentTime)) return true;

        var enemies = defender ? AttackerPositions() : Array.Empty<Vec2>();
        if (defender) lastFlankCheck = Mission.CurrentTime;
        var markers = AttackerMarkers(out var forward);
        if (markers.Count == 0) return false;
        var gate = Mission.Scene.FindEntityWithTag("outer_gate");
        if (gate != null)
            forward = (gate.GetGlobalFrame().origin.AsVec2 - markers[0]).Normalized();

        var ground = FindPositions(side, markers, forward, enemies, Project, previous, allowOccupiedFlank);
        if (ground.Count == 0) return false;
        direction = forward;
        positions[side] = ground;
        return true;
    }

    private Vec2[] AttackerPositions() => pendingAttackers().Concat(Mission.Agents
        .Where(agent => agent.IsActive() && agent.Team?.Side == BattleSideEnum.Attacker)
        .Select(agent => agent.Position.AsVec2)).ToArray();

    private Vec3? Project(Vec2 point)
    {
        if (!Mission.IsPositionInsideBoundaries(point)) return null;
        var position = new Vec3(point.X, point.Y, Mission.Scene.GetTerrainHeight(point) + 5f);
        position.z = Mission.Scene.GetGroundHeightAtPosition(position);
        return TryGetFace(Mission, position, out int group) && IsExterior(group) ? position : (Vec3?)null;
    }

    public IReadOnlyList<Vec2> AttackerMarkers(out Vec2 forward)
    {
        var facing = Vec2.Forward;
        var markers = new List<Vec2>();
        for (int i = 0; i < (int)FormationClass.NumberOfAllFormations; i++)
        {
            string tag = "attacker_" + ((FormationClass)i).GetName().ToLowerInvariant();
            AddMarker(tag);
            AddMarker(tag + "_reinforcement");
        }
        forward = facing;
        return markers;

        void AddMarker(string tag)
        {
            var entity = Mission.Scene.FindEntityWithTag(tag);
            if (entity == null) return;
            var frame = entity.GetGlobalFrame();
            if (markers.Count == 0) facing = frame.rotation.f.AsVec2.Normalized();
            markers.Add(frame.origin.AsVec2);
        }
    }

    internal static Queue<Vec3> FindPositions(BattleSideEnum side, IReadOnlyList<Vec2> markers,
        Vec2 forward, Vec2[] enemies, Func<Vec2, Vec3?> project, Queue<Vec3> previous = null, bool allowOccupiedFlank = false)
    {
        if (previous != null && previous.All(frame => Clearance(frame.AsVec2, enemies) >= SafeDistanceSquared))
            return previous;

        var offsets = side == BattleSideEnum.Attacker ? AttackerOffsets : DefenderOffsets;
        var blocked = new List<List<(Vec3 Frame, float Clearance)>>();
        foreach (float offset in offsets)
        {
            var flank = CollectFlank(offset, markers, forward, enemies, project);
            var clear = FindClearPositions(flank);
            if (clear.Count >= MinimumPositions) return clear;
            if (allowOccupiedFlank && flank.Count > 0) blocked.Add(flank);
        }

        // Never block a mixed reinforcement wave behind a relief soldier. All candidates
        // are still outside and clear of the camp. A first entry needs a clear flank.
        return FindSafestPositions(blocked);
    }

    private static List<(Vec3 Frame, float Clearance)> CollectFlank(float offset, IReadOnlyList<Vec2> markers,
        Vec2 forward, Vec2[] enemies, Func<Vec2, Vec3?> project)
    {
        var right = new Vec2(forward.Y, -forward.X);
        var center = markers[0] + right * offset;
        var flank = new List<(Vec3 Frame, float Clearance)>();
        for (int row = 0; row < Rows; row++)
        {
            for (int column = -ColumnsEachSide; column <= ColumnsEachSide; column++)
            {
                var point = center + right * (column * TroopSpacing) - forward * (row * TroopSpacing);
                if (offset != 0f && markers.Any(marker => (point - marker).LengthSquared < CampClearanceSquared))
                    continue;
                if (project(point) is Vec3 frame)
                    flank.Add((frame, Clearance(point, enemies)));
            }
        }
        return flank;
    }

    private static Queue<Vec3> FindClearPositions(List<(Vec3 Frame, float Clearance)> flank) =>
        new(flank.Where(p => p.Clearance >= SafeDistanceSquared).Select(p => p.Frame));

    private static Queue<Vec3> FindSafestPositions(List<List<(Vec3 Frame, float Clearance)>> blocked)
    {
        var fallback = new Queue<Vec3>();
        float bestClearance = -1f;
        foreach (var flank in blocked)
        {
            var safest = flank.OrderByDescending(p => p.Clearance).Take(MinimumPositions).ToArray();
            float nearest = safest.Last().Clearance;
            if (nearest <= bestClearance) continue;
            bestClearance = nearest;
            fallback = new Queue<Vec3>(safest.Select(p => p.Frame));
        }
        return fallback;
    }

    private static float Clearance(Vec2 point, Vec2[] enemies)
    {
        float nearest = float.MaxValue;
        foreach (var enemy in enemies)
            nearest = Math.Min(nearest, (point - enemy).LengthSquared);
        return nearest;
    }

    public static bool TryGetFace(Mission mission, Vec3 position, out int group)
        => mission.Scene.GetNavigationMeshForPosition(position, out group, 1.5f, true) != UIntPtr.Zero;

    // Native siege AI compares the last digit (CountUnitsOnNavMeshIDMod10).
    public static bool IsExterior(int group) => group >= 0 && group % 10 != TeamAISiegeComponent.InsideCastleNavMeshID;

    /// <summary>The local party is ready before setup. A transferred reserve may need the other side's frames.</summary>
    public void Place(AgentBuildData data)
    {
        if (data.AgentOrigin is not CoopAgentOrigin origin || !origin.DeployOutside) return;
        var side = data.AgentTeam.Side;

        // A failed refresh keeps the last usable positions for this side.
        if (Mission.IsDeploymentFinished || !positions.ContainsKey(side)) TryPrepare(side, allowOccupiedFlank: true);
        if (!positions.TryGetValue(side, out var frames))
            throw new InvalidOperationException($"No ground outside the walls for {side} party {origin.MapEventPartyId} in {player.MapEventId}");

        var position = frames.Dequeue();
        frames.Enqueue(position);
        data.InitialPosition(position).InitialDirection(direction);
    }

    internal void Record(Agent agent, AgentBuildData data)
    {
        if (agent?.Origin is not CoopAgentOrigin origin) return;
        if (!Mission.IsDeploymentFinished && origin.DeployOutside && data.AgentInitialPosition.HasValue)
            deployment[agent] = data.AgentInitialPosition.Value;
    }

    /// <summary>Native team setup can move troops after SpawnAgent. Restore them before broadcasting positions.</summary>
    public void Commit()
    {
        foreach (var pair in deployment)
            if (pair.Key.IsActive()) pair.Key.TeleportToPosition(pair.Value);
        deployment.Clear();
    }
}
