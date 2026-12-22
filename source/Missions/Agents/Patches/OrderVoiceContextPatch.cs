using HarmonyLib;
using Common.Messaging;
using Common.Util;
using GameInterface;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// Captures the issuer's voice and accepted pose during PlayOrderGestures. Only its successful finalizer
/// publishes the combined presentation. Formation selection voices still run through the MakeVoice prefix.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(MissionModule.AgentVoicePatchCategory)]
internal static class OrderVoiceContextPatch
{
    [ThreadStatic]
    private static int contextDepth;

    [ThreadStatic]
    private static OrderScope current;

    internal static bool IsActive => contextDepth > 0;

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyPrefix]
    private static void PlayOrderGesturesPrefix(OrderController __instance, OrderType orderType, out OrderScope __state)
    {
        __state = current;
        Enter();
        current = null;
        Agent issuer = __instance.Owner;
        if (AllowedThread.IsThisThreadAllowed() || issuer == null || issuer != Mission.Current?.MainAgent) return;

        // Suppress MakeVoice only when this mission can deliver the issuer's callout.
        if (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry) || !registry.IsLocallyControlled(issuer))
            return;

        current = new OrderScope { Issuer = issuer, Order = orderType, Depth = contextDepth };
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CaptureGesture(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var (start, end) = OrderGestureReplayPatch.FindGestureBlock(codes);
        var snapshot = AccessTools.Method(typeof(OrderVoiceContextPatch), nameof(SnapshotGesture));
        var record = AccessTools.Method(typeof(OrderVoiceContextPatch), nameof(RecordAcceptance));
        for (int i = 0; i < codes.Count; i++)
        {
            if (i == start) yield return new CodeInstruction(OpCodes.Call, snapshot).MoveLabelsFrom(codes[i]);
            yield return codes[i];
            if (i < start || i >= end || !codes[i].Calls(OrderGestureReplayPatch.SetActionChannel)) continue;

            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Call, record);
        }
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyFinalizer]
    private static void PlayOrderGesturesFinalizer(OrderScope __state, Exception __exception)
    {
        var order = current;
        current = __state;
        Exit();
        if (__exception != null || order == null) return;

        if (order.VoiceTypeId != null || order.Gesture.HasValue)
            MessageBroker.Instance.Publish(order.Issuer,
                new AgentVoicePlayed(order.Issuer, order.VoiceTypeId, order.Gesture));
    }

    internal static bool TryCaptureVoice(Agent issuer, string voiceTypeId)
    {
        if (current == null || current.Issuer != issuer || current.Depth != contextDepth) return false;
        current.VoiceTypeId = voiceTypeId;
        return true;
    }

    private static void SnapshotGesture()
    {
        var order = current;
        if (order != null && AgentEquipmentData.TryReadWieldedWeaponClass(order.Issuer, out var weapon))
            order.Inputs = new OrderGestureData(order.Order, weapon, order.Issuer.HasMount, order.Issuer.GetIsLeftStance());
    }

    private static void RecordAcceptance(bool accepted)
    {
        if (accepted && current != null) current.Accepted = true;
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayFormationSelectedGesture))]
    [HarmonyPrefix]
    private static void PlayFormationSelectedGesturePrefix() => Enter();

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayFormationSelectedGesture))]
    [HarmonyFinalizer]
    private static void PlayFormationSelectedGestureFinalizer() => Exit();

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.SelectAllFormations),
        new[] { typeof(Agent), typeof(bool) })]
    [HarmonyPrefix]
    private static void SelectAllFormationsPrefix() => Enter();

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.SelectAllFormations),
        new[] { typeof(Agent), typeof(bool) })]
    [HarmonyFinalizer]
    private static void SelectAllFormationsFinalizer() => Exit();

    internal static void Enter()
    {
        contextDepth++;
    }

    internal static void Exit()
    {
        contextDepth--;
    }

    private sealed class OrderScope
    {
        internal Agent Issuer;
        internal OrderType Order;
        internal int Depth;
        internal OrderGestureData? Inputs;
        internal bool Accepted;
        internal string VoiceTypeId;
        internal OrderGestureData? Gesture => Accepted ? Inputs : null;
    }
}
