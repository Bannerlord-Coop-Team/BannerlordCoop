using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Utils;

/// <summary>
/// Drops the one goods grant from a vanilla quest method a client still runs, for quests whose goods the server grants on
/// its own path. Apply it from a <see cref="HarmonyTranspiler"/> on that method.
/// </summary>
public static class ItemGrantSkipTranspiler
{
    private static readonly MethodInfo AddToCounts =
        AccessTools.Method(typeof(ItemRoster), nameof(ItemRoster.AddToCounts), new[] { typeof(ItemObject), typeof(int) });
    private static readonly MethodInfo Skip = AccessTools.Method(typeof(ItemGrantSkipTranspiler), nameof(SkipItemGrant));

    /// <summary>
    /// Replaces the method's single <c>AddToCounts(ItemObject, int)</c> call, and throws if vanilla no longer has exactly one.
    /// </summary>
    public static IEnumerable<CodeInstruction> SkipSingleItemGrant(IEnumerable<CodeInstruction> instructions, string grantDescription)
    {
        var replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(AddToCounts))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = Skip;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1) throw new InvalidOperationException($"{grantDescription} no longer grants its goods with one AddToCounts call");
    }

    // Takes the roster and AddToCounts' arguments off the stack, -1 stands in for the discarded AddToCounts result
    private static int SkipItemGrant(ItemRoster roster, ItemObject item, int count) => -1;
}
