using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents;

/// <summary>Describes the installed game's order gesture block and its action names.</summary>
internal static class OrderGestureBlock
{
    internal static readonly MethodInfo SetActionChannel =
        AccessTools.Method(typeof(Agent), nameof(Agent.SetActionChannel));
    internal static readonly MethodInfo GetIsLeftStance =
        AccessTools.Method(typeof(Agent), nameof(Agent.GetIsLeftStance));
    private static readonly Lazy<HashSet<string>> GestureActionNames = new Lazy<HashSet<string>>(ReadGestureActionNames);

    internal static bool OwnsGesture(string actionName) =>
        actionName != null && GestureActionNames.Value.Contains(actionName);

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
        var owner = AccessTools.Field(typeof(OrderController), nameof(OrderController.Owner));
        bool boundsMatch = selection > 0
            && gestureStart + 1 < gestureEnd
            && gestureEnd + 2 < codes.Count;
        bool guardMatches = boundsMatch
            && codes[selection - 1].opcode == OpCodes.Ldarg_0
            && codes[selection + 1].Calls(getCount)
            && codes[selection + 2].LoadsConstant(0)
            && (codes[selection + 3].opcode == OpCodes.Ble
                || codes[selection + 3].opcode == OpCodes.Ble_S);
        bool startsWithOwner = boundsMatch
            && codes[gestureStart].opcode == OpCodes.Ldarg_0
            && codes[gestureStart + 1].LoadsField(owner);
        bool acknowledgmentLoopMatches = boundsMatch
            && codes[gestureEnd].opcode == OpCodes.Ldarg_0
            && codes[gestureEnd + 2].Calls(getEnumerator);
        if (!boundsMatch || !guardMatches || !startsWithOwner || !acknowledgmentLoopMatches)
            throw new InvalidOperationException(
                $"Unexpected issuer gesture block in OrderController.PlayOrderGestures: bounds {boundsMatch}, guard {guardMatches}, owner {startsWithOwner}, acknowledgment {acknowledgmentLoopMatches}.");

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
}
