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
    internal static readonly MethodInfo SetActionChannel =
        AccessTools.Method(typeof(Agent), nameof(Agent.SetActionChannel));
    internal static readonly MethodInfo GetIsLeftStance =
        AccessTools.Method(typeof(Agent), nameof(Agent.GetIsLeftStance));
    private static readonly FieldInfo Owner = AccessTools.Field(typeof(OrderController), nameof(OrderController.Owner));
    private static readonly Lazy<HashSet<string>> GestureActionNames = new Lazy<HashSet<string>>(ReadGestureActionNames);

    internal static bool OwnsGesture(string actionName) =>
        actionName != null && GestureActionNames.Value.Contains(actionName);

    private static HashSet<string> ReadGestureActionNames()
    {
        var method = AccessTools.Method(typeof(OrderController), nameof(OrderController.PlayOrderGestures));
        var codes = PatchProcessor.GetOriginalInstructions(method);
        var (start, end) = FindGestureBlock(codes);
        var fields = codes.Skip(start).Take(end - start)
            .Where(code => code.opcode == OpCodes.Ldsfld && code.operand is FieldInfo field
                && field.DeclaringType == typeof(ActionIndexCache))
            .Select(code => ((FieldInfo)code.operand).Name);
        return new HashSet<string>(fields, StringComparer.Ordinal);
    }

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
        var (start, end) = FindGestureBlock(codes);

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
            else if (code.Calls(GetIsLeftStance))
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

    internal static (int Start, int End) FindGestureBlock(List<CodeInstruction> codes)
    {
        var selectedFormations = AccessTools.Field(typeof(OrderController), nameof(OrderController._selectedFormations));
        var getCount = AccessTools.PropertyGetter(typeof(List<Formation>), nameof(List<Formation>.Count));
        var getEnumerator = AccessTools.Method(typeof(List<Formation>), nameof(List<Formation>.GetEnumerator));
        var selections = codes.Select((code, index) => (code, index))
            .Where(entry => entry.code.LoadsField(selectedFormations))
            .Select(entry => entry.index).ToArray();
        if (selections.Length != 2)
            throw new InvalidOperationException("Missing order gesture and acknowledgment boundaries.");

        int selection = selections[0];
        int gestureStart = selection + 4;
        int gestureEnd = selections[1] - 1;
        // Expected shape before the gesture block: ldarg.0; ldfld _selectedFormations; callvirt get_Count; ldc.i4.0; ble.
        // Expected shape after the gesture block: ldarg.0; ldfld _selectedFormations; callvirt GetEnumerator.
        if (selection == 0 || gestureStart + 1 >= gestureEnd || gestureEnd + 2 >= codes.Count
            || codes[selection - 1].opcode != OpCodes.Ldarg_0 || !codes[selection + 1].Calls(getCount)
            || !codes[selection + 2].LoadsConstant(0)
            || (codes[selection + 3].opcode != OpCodes.Ble && codes[selection + 3].opcode != OpCodes.Ble_S)
            || codes[gestureStart].opcode != OpCodes.Ldarg_0 || !codes[gestureStart + 1].LoadsField(Owner)
            || codes[gestureEnd].opcode != OpCodes.Ldarg_0 || !codes[gestureEnd + 2].Calls(getEnumerator))
            throw new InvalidOperationException("Unexpected issuer gesture block in OrderController.PlayOrderGestures.");

        const int expectedActions = 8;
        const int expectedStanceReads = 6;
        var gesture = codes.Skip(gestureStart).Take(gestureEnd - gestureStart);
        int actionCalls = gesture.Count(code => code.Calls(SetActionChannel));
        int stanceReads = gesture.Count(code => code.Calls(GetIsLeftStance));
        if (actionCalls != expectedActions || stanceReads != expectedStanceReads)
            throw new InvalidOperationException(
                $"Unexpected gesture calls in OrderController.PlayOrderGestures: {actionCalls} actions, {stanceReads} stance reads.");

        return (gestureStart, gestureEnd);
    }
}
