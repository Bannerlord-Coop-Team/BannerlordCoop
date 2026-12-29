using Common.Logging;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>Keep the companion's general formation when a returning sergeant has no hero to place in it.</summary>
[HarmonyPatch(typeof(GeneralsAndCaptainsAssignmentLogic), nameof(GeneralsAndCaptainsAssignmentLogic.OnDeploymentFinished))]
internal class GeneralFormationNullPlayerPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var initialPlayer = AccessTools.PropertyGetter(typeof(Mission), nameof(Mission.InitialPlayerAgent));
        bool matched = false;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(initialPlayer)) continue;

            // The general has been placed. Only the player's placement remains.
            matched = true;
            var present = generator.DefineLabel();
            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Brtrue_S, present);
            yield return new CodeInstruction(OpCodes.Pop);
            yield return new CodeInstruction(OpCodes.Ret);
            yield return new CodeInstruction(OpCodes.Nop) { labels = { present } };
        }

        if (!matched)
            LogManager.GetLogger<GeneralFormationNullPlayerPatch>().Warning(
                "Could not guard InitialPlayerAgent during general placement. OnDeploymentFinished may have changed.");
    }
}
