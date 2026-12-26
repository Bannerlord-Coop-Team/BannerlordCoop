#if DEBUG
using HarmonyLib;
using Missions.Agents.Extensions;
using NavalDLC.Missions.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.MountAndBlade;

namespace Missions.Naval;

/// <summary>
/// DEBUG: counts the puppets a ram impact spared here in <c>NavalContactProbe.ramPuppetsSpared</c>, read by the owner-side
/// ram kill check in doc/NavalBattles.md. PuppetDeathPatch is what spares them, in every build.
/// </summary>
// Every client ticks every ram, so this is the one place that can tell a ram's kill from other deaths.
[HarmonyPatch(typeof(MissionShipRam), nameof(MissionShipRam.OnTick))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class RamTickPatch
{
    // Routes the tick's one Agent.Die call through DieThenCountSparedPuppet; fails closed when vanilla's tick changed.
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var die = AccessTools.DeclaredMethod(typeof(Agent), nameof(Agent.Die), new[] { typeof(Blow), typeof(Agent.KillInfo) });
        var dieThenCount = AccessTools.DeclaredMethod(typeof(RamTickPatch), nameof(DieThenCountSparedPuppet));
        var result = instructions.ToList();
        int replaced = 0;
        foreach (var instruction in result)
        {
            if (!instruction.Calls(die)) continue;

            instruction.opcode = OpCodes.Call;
            instruction.operand = dieThenCount;
            replaced++;
        }

        if (replaced != 1) throw new InvalidOperationException("Ram tick kill call changed.");
        return result;
    }

    /// <summary>[Game thread] Vanilla's ram kill blow, then counts another owner's puppet that survived it.</summary>
    internal static void DieThenCountSparedPuppet(Agent agent, Blow blow, Agent.KillInfo killInfo)
    {
        agent.Die(blow, killInfo);

        if (agent.IsActive() && NavalMissionTracker.IsActiveHere() && agent.IsPuppet())
            NavalContactProbe.CountSparedRamPuppet(agent);
    }
}
#endif
