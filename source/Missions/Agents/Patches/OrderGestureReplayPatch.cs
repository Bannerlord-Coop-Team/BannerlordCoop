using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>Runs the installed game's issuer animation without changing orders or replaying troop sounds.</summary>
[HarmonyPatch]
[HarmonyPatchCategory(MissionModule.AgentVoicePatchCategory)]
internal static class OrderGestureReplayPatch
{
    private static readonly FieldInfo Owner = AccessTools.Field(typeof(OrderController), nameof(OrderController.Owner));

    [HarmonyReversePatch(HarmonyReversePatchType.Original)]
    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Play(Agent issuer, OrderType order, bool isLeftStance)
    {
        IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            ExtractGesture(instructions);
        // Harmony locates the local transpiler when it generates the stand-in.
        _ = (Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>>)Transpiler;
        throw new NotSupportedException("Order gesture reverse patch was not installed.");
    }

    private static IEnumerable<CodeInstruction> ExtractGesture(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var (start, end) = OrderGestureBlock.FindGestureBlock(codes);

        // In the stand-in, arg0 is the issuer, arg1 the order and arg2 the captured stance.
        // Dropping ldfld Owner makes this.Owner read arg0 directly.
        for (int i = start; i < end; i++)
        {
            var code = codes[i];
            if (code.LoadsField(Owner))
            {
                code.opcode = OpCodes.Nop;
                code.operand = null;
            }
            else if (code.Calls(OrderGestureBlock.GetIsLeftStance))
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(code);
                yield return new CodeInstruction(OpCodes.Ldarg_2);
                continue;
            }

            yield return code;
        }

        // Return before the acknowledgment loop.
        var exit = codes[end];
        exit.opcode = OpCodes.Ret;
        exit.operand = null;
        yield return exit;
    }

}
