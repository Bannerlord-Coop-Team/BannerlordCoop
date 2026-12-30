using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.PartyBases.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents;

/// <summary>Places relief parties before the engine creates their agents and keeps their frames through deployment.</summary>
public sealed class SiegeReliefDeployment : MissionLogic
{
    private readonly Dictionary<BattleSideEnum, Queue<Vec3>> positions = new();
    private readonly Dictionary<Agent, Vec3> deployment = new();
    private readonly Dictionary<Agent, Vec3> playerSpawns = new();
    private readonly List<(string PartyId, Vec3 Position)> troopSpawns = new();
    private Vec2 direction;
    private Func<IEnumerable<Vec2>> pendingAttackers;
    private float lastFlankCheck = -1f;

    private readonly string mapEventId;

    public bool EnterOutside { get; }
    public bool RequiresDefenderFlank =>
        (EnterOutside && PartyBase.MainParty.Side == BattleSideEnum.Defender) ||
        CoopTroopSupplierRegistry.GetSupplier(mapEventId, BattleSideEnum.Defender)?.RequiresExterior == true;

    public IReadOnlyDictionary<Agent, Vec3> PlayerSpawns => playerSpawns;

    public IReadOnlyList<(string PartyId, Vec3 Position)> TroopSpawns => troopSpawns;

    public SiegeReliefDeployment(string mapEventId, bool enterOutside)
    {
        this.mapEventId = mapEventId;
        EnterOutside = enterOutside;
    }

    /// <summary>SetupTeams can spawn the whole party synchronously. Resolve safe ground before it starts.</summary>
    public bool TryPrepare(Func<IEnumerable<Vec2>> pendingAttackers, IEnumerable<Vec2> currentBatch = null)
    {
        this.pendingAttackers = pendingAttackers;
        foreach (var supplier in CoopTroopSupplierRegistry.GetSuppliers(mapEventId))
        {
            if (supplier.RequiresExterior && !TryPrepare(supplier.Side, currentBatch)) return false;
        }
        return !EnterOutside || TryPrepare(PartyBase.MainParty.Side, currentBatch);
    }

    internal bool TryPrepare(BattleSideEnum side, IEnumerable<Vec2> currentBatch = null)
    {
        // A native wave can drain over many frames. Check once per spawn tick, including
        // queued recovery troops, before removing anything from either queue.
        positions.TryGetValue(side, out var previous);
        bool defender = side == BattleSideEnum.Defender;
        if (pendingAttackers == null) return false;
        if (!defender && previous != null) return previous.Count > 0;
        if (defender && lastFlankCheck == Mission.CurrentTime) return previous?.Count > 0;

        var markers = AttackerMarkers(out direction);
        if (markers.Count == 0) return false;

        var enemies = defender ? pendingAttackers().Concat(currentBatch ?? Array.Empty<Vec2>()).Concat(Mission.Agents
            .Where(agent => agent.IsActive() && agent.Team?.Side == BattleSideEnum.Attacker)
            .Select(agent => agent.Position.AsVec2)).ToArray() : Array.Empty<Vec2>();
        var gate = Mission.Scene.FindEntityWithTag("outer_gate");
        if (gate != null)
            direction = (gate.GetGlobalFrame().origin.AsVec2 - markers[0]).Normalized();

        var ground = FindPositions(side, markers, direction, enemies, Project, previous);
        positions[side] = ground;
        if (defender) lastFlankCheck = Mission.CurrentTime;
        return ground.Count > 0;

        Vec3? Project(Vec2 point)
        {
            if (!Mission.IsPositionInsideBoundaries(point)) return null;
            var position = new Vec3(point.X, point.Y, Mission.Scene.GetTerrainHeight(point) + 5f);
            position.z = Mission.Scene.GetGroundHeightAtPosition(position);
            return TryGetFace(Mission, position, out int group) && IsExterior(group) ? position : (Vec3?)null;
        }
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

    // Sample behind the attack line. A defender tries both flanks, never the attacker area.
    internal static Queue<Vec3> FindPositions(BattleSideEnum side, IReadOnlyList<Vec2> markers,
        Vec2 forward, Vec2[] enemies, Func<Vec2, Vec3?> project, Queue<Vec3> previous = null)
    {
        var right = new Vec2(forward.Y, -forward.X);
        var firstFlank = right;
        if (previous?.Count > 0)
        {
            // These frames already passed the static marker and navmesh checks.
            if (previous.All(frame => ClearOfEnemies(frame.AsVec2, enemies))) return previous;

            var offset = previous.Peek().AsVec2 - markers[0];
            if (offset.X * right.X + offset.Y * right.Y > 0f) firstFlank = right * -1f;
        }

        var result = new Queue<Vec3>();
        foreach (var center in CandidateCenters(side, markers[0], firstFlank))
        {
            for (int row = 0; row < 24; row++)
            {
                for (int column = -12; column <= 12; column++)
                {
                    var point = center + right * (column * 1.6f) - forward * (row * 1.6f);
                    if (side == BattleSideEnum.Defender &&
                        (markers.Any(marker => (point - marker).LengthSquared < 60f * 60f) || !ClearOfEnemies(point, enemies)))
                        continue;
                    if (project(point) is Vec3 position) result.Enqueue(position);
                }
            }
            if (result.Count >= 25) break;
            result.Clear();
        }
        return result;
    }

    private static IEnumerable<Vec2> CandidateCenters(BattleSideEnum side, Vec2 origin, Vec2 firstFlank)
    {
        if (side == BattleSideEnum.Attacker)
        {
            yield return origin;
            yield break;
        }

        foreach (float offset in new[] { 95f, -95f, 130f, -130f, 75f, -75f })
            yield return origin + firstFlank * offset;
    }

    private static bool ClearOfEnemies(Vec2 point, Vec2[] enemies)
    {
        foreach (var enemy in enemies)
            if ((point - enemy).LengthSquared < 25f * 25f) return false;
        return true;
    }

    public static bool TryGetFace(Mission mission, Vec3 position, out int group)
        => mission.Scene.GetNavigationMeshForPosition(position, out group, 1.5f, true) != UIntPtr.Zero;

    // Native siege AI compares the last digit (CountUnitsOnNavMeshIDMod10).
    public static bool IsExterior(int group) => group >= 0 && group % 10 != TeamAISiegeComponent.InsideCastleNavMeshID;

    internal bool NeedsExterior(CoopAgentOrigin origin)
    {
        if (origin.DeployOutside) return true;
        var party = origin.Party?.MobileParty;
        return EnterOutside && party != null && (party == MobileParty.MainParty || party.AttachedTo == MobileParty.MainParty);
    }

    /// <summary>The local party is ready before setup. A transferred reserve may need the other side's frames.</summary>
    public void Place(AgentBuildData data)
    {
        if (data.AgentOrigin is not CoopAgentOrigin origin || !NeedsExterior(origin)) return;
        var side = data.AgentTeam.Side;

        var frames = positions[side];
        var position = frames.Dequeue();
        frames.Enqueue(position);
        data.InitialPosition(position).InitialDirection(direction);
    }

    internal void Record(Agent agent, AgentBuildData data)
    {
        if (agent?.Origin is not CoopAgentOrigin origin) return;
        if (origin.Party?.IsPlayerParty() == true)
        {
            if (agent.Character == origin.Party.LeaderHero?.CharacterObject)
                playerSpawns[agent] = agent.Position;
            else if (agent.IsHuman)
                troopSpawns.Add((origin.MapEventPartyId, agent.Position));
        }

        if (!Mission.IsDeploymentFinished && NeedsExterior(origin) && data.AgentInitialPosition.HasValue)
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
