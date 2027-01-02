using Common.Logging;
using GameInterface.Services.MapEvents;
using Missions.Agents.Extensions;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Gives the local player's hero its own place at Start Battle when other player heroes share its formation.</summary>
public interface IArmyHeroSpacing
{
    /// <summary>[Game thread] Moves the local hero, and its horse, to the spot the frozen plan gives it, if any. A player
    /// rejoining after Start Battle also lines up there, at the deployment line.</summary>
    void Apply(NetworkArmyPlan plan, BattleArmy army, string ownControllerId);
}

// Every client puts its own hero on the same local formation spot, so players sharing a formation started inside
// each other and pushed apart. The first hero keeps its spot; the others line up ahead of the front rank.
/// <inheritdoc cref="IArmyHeroSpacing"/>
public class ArmyHeroSpacing : IArmyHeroSpacing
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyHeroSpacing>();

    private const float AheadOfFrontRank = 4f;
    private const float SideSpacing = 3f;
    private const float RetryStep = 3f;
    private const int Attempts = 3;

    public void Apply(NetworkArmyPlan plan, BattleArmy army, string ownControllerId)
    {
        // Ordinary battles have no army.
        if (plan?.Layout?.Formations == null || army == null) return;
        if (Spot(plan, army.Controllers, ownControllerId) is not { } spot) return;
        var mission = Mission.Current;
        var hero = mission.MainAgent;
        if (!hero.IsLive()) return;
        // Teleporting the horse carries its rider, as the movement interpolator relies on.
        var agent = hero.MountAgent.IsLive() ? hero.MountAgent : hero;
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            float ahead = AheadOfFrontRank + (attempt * RetryStep);
            var position = Position(spot.Slot.Position, spot.Slot.Direction.Normalized(), spot.Index, ahead);
            if (!TryGround(mission, position, out var ground)) continue;
            agent.TeleportToPosition(ground);
            Logger.Information("[BattleSync] Moved the local hero to spot {Index} of slot {Slot} at {Position}",
                spot.Index, spot.Slot.Slot, ground);
            return;
        }
        Logger.Warning("[BattleSync] No clear ground for the local hero's spot {Index} of slot {Slot}", spot.Index, spot.Slot.Slot);
    }

    // The slot whose front rank this controller's hero lines up ahead of, and its place in that line. Null keeps it where it is.
    internal static (ArmyFormation Slot, int Index)? Spot(NetworkArmyPlan plan,
        IReadOnlyList<string> controllers, string ownControllerId)
    {
        var claims = (plan.Claims ?? Array.Empty<ArmyClaim>())
            .Where(c => controllers.Contains(c.ControllerId)).ToList();
        var laidOut = plan.Layout.Formations.Where(f => !f.IsUnassigned && f.Width > 0).OrderBy(f => f.Slot).ToList();
        var own = claims.FirstOrDefault(c => c.ControllerId == ownControllerId);
        if (own != null)
        {
            var slot = laidOut.FirstOrDefault(f => f.Slot == own.Slot);
            if (slot == null) return null;
            int index = Movers(slot, claims).IndexOf(own.ControllerId);
            if (index < 0) return null;
            return (slot, index);
        }
        // Heroes nobody seated stay with the generals. The first keeps its place, the rest line up ahead of the first laid-out slot.
        var unseated = controllers.Where(id => claims.All(c => c.ControllerId != id)).ToList();
        int place = unseated.IndexOf(ownControllerId);
        var front = laidOut.FirstOrDefault();
        if (place <= 0 || front == null) return null;
        // After that slot's own movers, so no spot is shared.
        int lineIndex = Movers(front, claims).Count + place - 1;
        return (front, lineIndex);
    }

    // Controllers who move in this slot, in the same order on every client. The player captain, else the first supporter,
    // keeps the front-middle spot unless the plan names an NPC captain. The plan coordinator clears a captain a player displaced.
    private static List<string> Movers(ArmyFormation slot, List<ArmyClaim> claims)
    {
        var movers = claims.Where(c => c.Slot == slot.Slot).OrderByDescending(c => c.Captain).Select(c => c.ControllerId).ToList();
        if (slot.Captain == Guid.Empty && movers.Count > 0) movers.RemoveAt(0);
        return movers;
    }

    // Spots fill outward from the centre of the line: 0, right 1, left 1, right 2, ...
    internal static Vec2 Position(Vec2 anchor, Vec2 direction, int index, float ahead)
    {
        int distance = (index + 1) / 2;
        int side = index % 2 == 1 ? distance : -distance;
        return anchor + (direction * ahead) + (direction.RightVec() * (side * SideSpacing));
    }

    // A spot inside the boundary with a walkable navmesh face under it.
    internal static bool TryGround(Mission mission, Vec2 position, out Vec3 ground)
    {
        ground = default;
        if (!mission.IsPositionInsideBoundaries(position) || mission.IsPositionInsideAnyBlockerNavMeshFace2D(position)) return false;
        float z = new WorldPosition(mission.Scene, UIntPtr.Zero, new Vec3(position, 0f), hasValidZ: false).GetNavMeshZ();
        if (float.IsNaN(z)) return false;
        ground = new Vec3(position, z);
        return true;
    }
}
