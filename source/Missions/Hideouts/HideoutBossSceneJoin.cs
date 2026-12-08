using System;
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
    internal const int SideSlots = 5;
    internal const float DistanceFromBoss = 2f;
    internal const float MinBossDistance = 0.01f;

    private bool sawCutscene;
    private bool joined;

    public void Tick(HideoutPhase phase, Agent hero, Agent leader, Agent boss)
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
            hero.TeleportToPosition(BehindLeader(leader.Position, boss.Position, hero.Origin?.UniqueSeed ?? 0));
            return;
        }
        hero.TeleportToPosition(BesideBoss(boss));
    }

    internal static Vec3 BehindLeader(Vec3 leader, Vec3 boss, int heroSeed)
    {
        var toBoss = (boss - leader).AsVec2;
        float distanceToBoss = toBoss.Normalize();
        if (distanceToBoss < MinBossDistance) toBoss = new Vec2(0f, 1f);
        // Each hero takes one of a row of slots centred on the leader, so several players do not land on one spot.
        int slot = Math.Abs(heroSeed % SideSlots) - (SideSlots / 2);
        var back = toBoss * -DistanceBehindLeader;
        var sideways = toBoss.LeftVec() * (slot * SideSpacing);
        return leader + (back + sideways).ToVec3();
    }

    internal static Vec3 BesideBoss(Agent boss)
        => boss.Position + (boss.GetMovementDirection() * DistanceFromBoss).ToVec3();
}
