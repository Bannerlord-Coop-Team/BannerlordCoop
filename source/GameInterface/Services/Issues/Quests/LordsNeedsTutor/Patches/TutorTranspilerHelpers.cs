using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

internal static class TutorTranspilerHelpers
{
    internal static IEnumerable<CodeInstruction> ReplaceSingleCall(
        IEnumerable<CodeInstruction> instructions, MethodInfo original, MethodInfo replacement)
    {
        var code = instructions.ToList();
        var count = code.Count(instruction => instruction.Calls(original));
        if (count != 1) throw new InvalidOperationException($"Expected one Tutor call to {original.Name}, found {count}.");
        return code.MethodReplacer(original, replacement);
    }
}
