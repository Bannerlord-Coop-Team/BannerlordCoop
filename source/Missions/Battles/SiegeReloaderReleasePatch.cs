using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// When a boulder picker finds no free point, vanilla attaches the machine's reloader to its formation while that
/// reloader still walks to a machine point, leaving it crewing the machine outside its detachment (#5312).
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(MissionModule.WeaponPickupPatchCategory)]
internal class SiegeReloaderReleasePatch
{
    // Mangonel and Trebuchet carry the same copy of the boulder pickup branch.
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(Mangonel), "OnTick");
        yield return AccessTools.DeclaredMethod(typeof(Trebuchet), "OnTick");
    }

    // Swaps the reloader's bare AttachUnit for a full release; an already swapped call is counted, not swapped again.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var attach = AccessTools.Method(typeof(Formation), nameof(Formation.AttachUnit));
        var release = AccessTools.Method(typeof(SiegeReloaderReleasePatch), nameof(ReleaseReloader));
        int releases = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(attach))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = release;
                releases++;
            }
            else if (instruction.Calls(release)) releases++;
            yield return instruction;
        }
        if (releases != 1)
            throw new InvalidOperationException($"Failed to bind the reloader release in {__originalMethod.DeclaringType}: {releases} found.");
    }

    // Takes AttachUnit's formation and agent off the stack, then stops the reloader using or walking to the machine
    // before attaching it, as vanilla's other detachment releases do.
    private static void ReleaseReloader(Formation _, Agent reloader) => reloader.TryAttachToFormation();
}
