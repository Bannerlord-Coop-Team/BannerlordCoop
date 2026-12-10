using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Hideouts;

/// <summary>
/// Native's boss cutscene only places the host's main agent and AI troops, and each client owns its hero's
/// position, so every other player moves its own hero in behind the host's leader.
/// </summary>
internal sealed class HideoutBossSceneJoin
{
    internal const float DistanceBehindLeader = 2f;
    internal const float SideSpacing = 1f;
    internal const float DistanceFromBoss = 2f;
    internal const float MinBossDistance = 0.01f;

    private bool sawCutscene;
    private bool joined;

    public void Tick(HideoutPhase phase, Agent hero, Agent leader, Agent boss, IEnumerable<Agent> agents)
    {
        // A player who arrives after the cutscene spawns beside an ally and is left there.
        sawCutscene |= phase == HideoutPhase.Cinematic;
        // The leader stands on its mark once the cutscene is over, so its position here has settled.
        bool cutsceneOver = phase is HideoutPhase.Conversation or HideoutPhase.Duel or HideoutPhase.BossBattle;
        if (joined || !sawCutscene || !cutsceneOver) return;
        if (hero?.IsActive() != true || boss?.IsActive() != true) return;
        joined = true;
        if (leader != hero && leader?.IsActive() == true)
        {
            hero.TeleportToPosition(BehindLeader(leader.Position, boss.Position, SlotOf(hero, agents, leader)));
            return;
        }
        hero.TeleportToPosition(BesideBoss(boss, SlotOf(hero, agents)));
    }

    /// <summary>
    /// The hero's place among the active player heroes ordered by seed, which every client sees alike,
    /// so no two players are given the same slot.
    /// </summary>
    internal static int SlotOf(Agent hero, IEnumerable<Agent> agents, Agent leader = null)
    {
        int seed = hero.Origin?.UniqueSeed ?? 0;
        return agents
            .Where(agent => agent != leader && agent != hero && agent.IsActive() && agent.Origin != null &&
                CoopHideoutMissionLogic.IsPlayerHero(agent))
            .Count(agent => agent.Origin.UniqueSeed < seed);
    }

    internal static Vec3 BehindLeader(Vec3 leader, Vec3 boss, int slot)
    {
        var toBoss = (boss - leader).AsVec2;
        float distanceToBoss = toBoss.Normalize();
        if (distanceToBoss < MinBossDistance) toBoss = new Vec2(0f, 1f);
        var back = toBoss * -DistanceBehindLeader;
        return leader + (back + Sideways(toBoss, slot)).ToVec3();
    }

    internal static Vec3 BesideBoss(Agent boss, int slot)
    {
        var facing = boss.GetMovementDirection();
        return boss.Position + (facing * DistanceFromBoss + Sideways(facing, slot)).ToVec3();
    }

    // Slots fill outward from the centre of the row: 0, left 1, right 1, left 2, ...
    private static Vec2 Sideways(Vec2 forward, int slot)
    {
        int offset = (slot + 1) / 2 * (slot % 2 == 1 ? 1 : -1);
        return forward.LeftVec() * (offset * SideSpacing);
    }
}
