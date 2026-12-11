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

    public void Tick(HideoutPhase phase, Agent hero, Agent leader, Agent boss, IEnumerable<Agent> playerHeroes)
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
            hero.TeleportToPosition(BehindLeader(leader.Position, boss.Position, SlotOf(hero, playerHeroes, leader)));
            return;
        }
        // With no leader to follow, nobody heads the row, so every other player hero counts toward the slot.
        hero.TeleportToPosition(BesideBoss(boss.Position, boss.GetMovementDirection(), SlotOf(hero, playerHeroes, leader: null)));
    }

    /// <summary>
    /// The hero's rank by seed among the other player heroes, leaving out the leader who heads the row,
    /// so players who see the same heroes are given different slots.
    /// </summary>
    internal static int SlotOf(Agent hero, IEnumerable<Agent> playerHeroes, Agent leader)
    {
        int heroSeed = hero.Origin?.UniqueSeed ?? 0;
        return playerHeroes.Count(other => other != leader && other != hero && other.Origin != null &&
            other.Origin.UniqueSeed < heroSeed);
    }

    internal static Vec3 BehindLeader(Vec3 leader, Vec3 boss, int slot)
    {
        var toBoss = (boss - leader).AsVec2;
        float distanceToBoss = toBoss.Normalize();
        if (distanceToBoss < MinBossDistance) toBoss = new Vec2(0f, 1f);
        var back = toBoss * -DistanceBehindLeader;
        return leader + (back + Sideways(toBoss, slot)).ToVec3();
    }

    internal static Vec3 BesideBoss(Vec3 boss, Vec2 facing, int slot)
        => boss + (facing * DistanceFromBoss + Sideways(facing, slot)).ToVec3();

    // Slots fill outward from the centre of the row: 0, left 1, right 1, left 2, ...
    private static Vec2 Sideways(Vec2 forward, int slot)
    {
        int distance = (slot + 1) / 2;
        int offset = slot % 2 == 1 ? distance : -distance;
        return forward.LeftVec() * (offset * SideSpacing);
    }
}
