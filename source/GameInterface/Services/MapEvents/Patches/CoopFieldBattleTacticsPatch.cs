using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// A side can lose its last party while the scene loads. Give that team the basic charge tactic so
/// EarlyStart finishes instead of throwing after the mission has already created its teams.
/// </summary>
[HarmonyPatch(typeof(MissionCombatantsLogic), nameof(MissionCombatantsLogic.EarlyStart))]
internal static class CoopFieldBattleTacticsPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        Func<IEnumerable<IBattleCombatant>, Func<IBattleCombatant, int>, int> max = Enumerable.Max;
        var codes = instructions.ToList();
        var maxCalls = codes.Where(code => code.Calls(max.Method)).ToArray();
        if (maxCalls.Length != 1)
            throw new InvalidOperationException($"Expected one tactics Max call in MissionCombatantsLogic.EarlyStart, found {maxCalls.Length}.");

        maxCalls[0].operand = AccessTools.Method(typeof(CoopFieldBattleTacticsPatch), nameof(MaxTactics));
        return codes;
    }

    private static int MaxTactics(IEnumerable<IBattleCombatant> combatants, Func<IBattleCombatant, int> getSkill)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive)
            return combatants.Max(getSkill);

        return combatants.Select(getSkill).DefaultIfEmpty(0).Max();
    }
}
