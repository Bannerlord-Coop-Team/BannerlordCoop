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
/// DEBUG: counts the puppets a ram impact would have killed here in <c>NavalContactProbe.ramPuppetsSpared</c>, read by the
/// owner-side ram kill check in doc/NavalBattles.md. PuppetDeathPatch is what keeps them alive, in every build.
/// </summary>
internal static class NavalRamKills
{
    /// <summary>[Game thread] Vanilla's ram kill blow, except that another owner's puppet is counted instead.</summary>
    internal static void DieUnlessPuppet(Agent agent, Blow blow, Agent.KillInfo killInfo)
    {
        if (NavalMissionTracker.IsActiveHere() && agent.IsPuppet())
        {
            NavalContactProbe.CountSparedRamPuppet(agent);
            return;
        }

        agent.Die(blow, killInfo);
    }
}

// Every client ticks every ram, so this is the one place that can tell a ram's kill from other deaths.
[HarmonyPatch(typeof(MissionShipRam), nameof(MissionShipRam.OnTick))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal class RamTickPatch
{
    // Routes the tick's one Agent.Die call through NavalRamKills.DieUnlessPuppet; fails closed when vanilla's tick changed.
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var die = AccessTools.DeclaredMethod(typeof(Agent), nameof(Agent.Die), new[] { typeof(Blow), typeof(Agent.KillInfo) });
        var dieUnlessPuppet = AccessTools.DeclaredMethod(typeof(NavalRamKills), nameof(NavalRamKills.DieUnlessPuppet));
        var result = instructions.ToList();
        int replaced = 0;
        foreach (var instruction in result)
        {
            if (!instruction.Calls(die)) continue;

            instruction.opcode = OpCodes.Call;
            instruction.operand = dieUnlessPuppet;
            replaced++;
        }

        if (replaced != 1) throw new InvalidOperationException("Ram tick kill call changed.");
        return result;
    }
}
#endif
