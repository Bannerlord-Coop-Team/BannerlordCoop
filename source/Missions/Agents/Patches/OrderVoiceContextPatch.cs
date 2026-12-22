using HarmonyLib;
using Common.Util;
using GameInterface;
using Missions.Agents.Handlers;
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
    internal static bool IsActive =>
        ContainerProvider.TryResolve<IOrderVoiceContext>(out var context) && context.IsActive;

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyPrefix]
    private static void PlayOrderGesturesPrefix(OrderController __instance, OrderType orderType,
        out IDisposable __state)
    {
        __state = null;
        if (!ContainerProvider.TryResolve<IOrderVoiceContext>(out var context)) return;

        Agent issuer = __instance.Owner;
        bool capture = !AllowedThread.IsThisThreadAllowed() && issuer != null &&
            issuer == Mission.Current?.MainAgent;
        if (capture && (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry) ||
            !registry.IsLocallyControlled(issuer)))
            capture = false;
        OrderGestureData? inputs = null;
        if (capture && AgentEquipmentData.TryReadWieldedWeaponClass(issuer, out var weapon))
            inputs = new OrderGestureData(orderType, weapon, issuer.HasMount, issuer.GetIsLeftStance());

        __state = context.BeginOrder(issuer, inputs, capture);
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CaptureGesture(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var (start, end) = OrderGestureReplayPatch.FindGestureBlock(codes);
        var record = AccessTools.Method(typeof(OrderVoiceContextPatch), nameof(RecordAcceptance));
        for (int i = 0; i < codes.Count; i++)
        {
            yield return codes[i];
            if (i < start || i >= end || !codes[i].Calls(OrderGestureReplayPatch.SetActionChannel)) continue;

            // Copy SetActionChannel's accepted result into the scope and leave the original on the stack for vanilla.
            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Call, record);
        }
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyFinalizer]
    private static void PlayOrderGesturesFinalizer(IDisposable __state, Exception __exception)
    {
        if (ContainerProvider.TryResolve<IOrderVoiceContext>(out var context))
            context.CompleteOrder(__state, __exception);
    }

    internal static bool TryCaptureVoice(Agent issuer, string voiceTypeId) =>
        ContainerProvider.TryResolve<IOrderVoiceContext>(out var context) &&
        context.TryCaptureVoice(issuer, voiceTypeId);

    private static void RecordAcceptance(bool accepted)
    {
        if (ContainerProvider.TryResolve<IOrderVoiceContext>(out var context))
            context.RecordAcceptance(accepted);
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
        if (ContainerProvider.TryResolve<IOrderVoiceContext>(out var context))
            context.Enter();
    }

    internal static void Exit()
    {
        if (ContainerProvider.TryResolve<IOrderVoiceContext>(out var context))
            context.Exit();
    }
}
