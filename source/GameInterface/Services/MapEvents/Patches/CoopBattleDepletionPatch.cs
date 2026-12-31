using System.Runtime.CompilerServices;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// In a coop field battle, determine side depletion (which drives victory/defeat in <c>BattleEndLogic</c>)
/// from the ACTUAL agents on the field, not the spawn logic's per-side count.
/// <para>
/// Each client only spawns the troops it owns, so <c>DefaultBattleMissionAgentSpawnLogic.NumberOfActiveTroops</c>
/// for a side it doesn't own is 0 even though that side is fully present as puppets (spawned via
/// <c>Mission.SpawnAgent</c>, which the spawn logic doesn't count). Native
/// <c>IsSideDepleted</c> = (one phase, NumberOfActiveTroops==0, RemainingSpawnNumber==0), so on a non-host the
/// enemy side reads "depleted" instantly → immediate false victory, and even the host's own side count is just
/// its own party (no client owns a whole side). Every client DOES have all agents (own + puppets), so counting
/// live agents per side is correct on all of them; a "has ever had agents" guard prevents declaring depletion
/// before a side's troops/puppets have spawned.
/// </para>
/// Only active in a coop battle; ordinary battles keep the native count-based check.
/// </summary>
[HarmonyPatch(typeof(DefaultBattleMissionAgentSpawnLogic), nameof(DefaultBattleMissionAgentSpawnLogic.IsSideDepleted))]
internal class CoopBattleDepletionPatch
{
    // Per spawn-logic (i.e. per mission): whether each side has ever had a live agent, so a side that simply
    // hasn't spawned/arrived yet isn't treated as depleted at the start.
    private static readonly ConditionalWeakTable<DefaultBattleMissionAgentSpawnLogic, bool[]> SideHadAgents = new();

    [HarmonyPrefix]
    internal static bool Prefix(DefaultBattleMissionAgentSpawnLogic __instance, BattleSideEnum side, ref bool __result)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive) return true;
        if (side != BattleSideEnum.Attacker && side != BattleSideEnum.Defender) return true;

        if (!ContainerProvider.TryResolve<IBattleReturnTracker>(out var tracker)) return true;

        var mission = Mission.Current;
        if (mission == null) { __result = false; return false; }

        int active = 0;
        foreach (var team in mission.Teams)
        {
            if (team.Side != side) continue;
            foreach (var agent in team.ActiveAgents)
                if (agent.IsHuman) active++;
        }

        var had = SideHadAgents.GetValue(__instance, _ => new bool[2]);
        if (active > 0) had[(int)side] = true;
        bool returnPending = tracker.HasPendingReturn(BattleSpawnGate.ActiveMapEventId, side);
        if (active > 0 || returnPending)
            __result = false;
        else
            // A side that never fielded may still be arriving unless its reserve timed out.
            __result = had[(int)side] || BattleSpawnGate.IsMissingReserveSideAccepted(side);
        return false; // skip the native count-based check
    }
}
