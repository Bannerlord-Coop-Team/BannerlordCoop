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

    private readonly string mapEventId;

    public bool EnterOutside { get; }
    public IReadOnlyDictionary<Agent, Vec3> PlayerSpawns => playerSpawns;

    public IReadOnlyList<(string PartyId, Vec3 Position)> TroopSpawns => troopSpawns;

    public SiegeReliefDeployment(string mapEventId, bool enterOutside)
    {
        this.mapEventId = mapEventId;
        EnterOutside = enterOutside;
    }

    /// <summary>SetupTeams can spawn the whole party synchronously. Resolve safe ground before it starts.</summary>
    public bool TryPrepare(IEnumerable<Vec2> pendingAttackers)
    {
        foreach (var supplier in CoopTroopSupplierRegistry.GetSuppliers(mapEventId))
        {
            if (supplier.RequiresExterior && !TryPrepare(supplier.Side, pendingAttackers)) return false;
        }
        return !EnterOutside || TryPrepare(PartyBase.MainParty.Side, pendingAttackers);
    }

    internal bool TryPrepare(BattleSideEnum side, IEnumerable<Vec2> pendingAttackers)
    {
        if (positions.ContainsKey(side)) return true;

        var markers = AttackerMarkers(out direction);
        if (markers.Count == 0) return false;

        var enemies = pendingAttackers.Concat(Mission.Agents
            .Where(agent => agent.IsActive() && agent.Team?.Side == BattleSideEnum.Attacker)
            .Select(agent => agent.Position.AsVec2)).ToArray();
        var gate = Mission.Scene.FindEntityWithTag("outer_gate");
        if (gate != null)
            direction = (gate.GetGlobalFrame().origin.AsVec2 - markers[0]).Normalized();

        var ground = FindPositions(side, markers, direction, enemies, Project);
        if (ground.Count == 0) return false;
        positions.Add(side, ground);
        return true;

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
        Vec2 forward, Vec2[] enemies, Func<Vec2, Vec3?> project)
    {
        var result = new Queue<Vec3>();
        var right = new Vec2(forward.Y, -forward.X);
        foreach (var center in CandidateCenters(side, markers[0], forward))
        {
            for (int row = 0; row < 24; row++)
            {
                for (int column = -12; column <= 12; column++)
                {
                    var point = center + right * (column * 1.6f) - forward * (row * 1.6f);
                    if (side == BattleSideEnum.Defender && !ClearOfAttackers(point, markers, enemies)) continue;
                    if (project(point) is Vec3 position) result.Enqueue(position);
                }
            }
            if (result.Count >= 25) break;
            result.Clear();
        }
        return result;
    }

    private static IEnumerable<Vec2> CandidateCenters(BattleSideEnum side, Vec2 origin, Vec2 forward)
    {
        if (side == BattleSideEnum.Attacker)
        {
            yield return origin;
            yield break;
        }

        var right = new Vec2(forward.Y, -forward.X);
        foreach (float offset in new[] { 95f, -95f, 130f, -130f, 75f, -75f })
            yield return origin + right * offset;
    }

    private static bool ClearOfAttackers(Vec2 point, IEnumerable<Vec2> markers, IEnumerable<Vec2> enemies)
        => markers.All(marker => (point - marker).LengthSquared >= 60f * 60f)
            && enemies.All(enemy => (point - enemy).LengthSquared >= 25f * 25f);

    public static bool TryGetFace(Mission mission, Vec3 position, out int group)
        => mission.Scene.GetNavigationMeshForPosition(position, out group, 1.5f, true) != UIntPtr.Zero;

    // Native siege AI compares the last digit (CountUnitsOnNavMeshIDMod10).
    public static bool IsExterior(int group) => group >= 0 && group % 10 != TeamAISiegeComponent.InsideCastleNavMeshID;

    private bool NeedsExterior(CoopAgentOrigin origin)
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
