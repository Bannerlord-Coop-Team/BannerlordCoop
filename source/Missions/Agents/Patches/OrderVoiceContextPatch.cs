using HarmonyLib;
using Common.Logging;
using Common.Util;
using Missions.Agents;
using GameInterface;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    private static readonly ILogger Logger = LogManager.GetLogger(typeof(OrderVoiceContextPatch));

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyPrefix]
    private static void PlayOrderGesturesPrefix(OrderController __instance, OrderType orderType,
        out IOrderScope __state)
    {
        __state = null;
        if (!ContainerProvider.TryResolve<IOrderVoiceContext>(out var context)) return;

        Agent issuer = __instance.Owner;
        // Suppress MakeVoice only when this mission can deliver the issuer's callout.
        bool capture = !AllowedThread.IsThisThreadAllowed() && issuer != null
            && issuer == Mission.Current?.MainAgent
            && ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry)
            && registry.IsLocallyControlled(issuer);
        if (!capture)
        {
            __state = context.BeginUncapturedScope();
            return;
        }

        OrderGestureData? inputs = null;
        if (AgentEquipmentData.TryReadWieldedWeaponClass(issuer, out var weapon))
            inputs = new OrderGestureData(orderType, weapon, issuer.HasMount, issuer.GetIsLeftStance());
        else
            Logger.Debug("Could not read wielded weapon class for order {OrderType} from issuer {Issuer}", orderType, issuer);

        __state = context.BeginOrder(issuer, inputs);
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CaptureGesture(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var (start, end) = OrderGestureBlock.FindGestureBlock(codes);
        var record = AccessTools.Method(typeof(OrderVoiceContextPatch), nameof(RecordAcceptance));
        for (int i = 0; i < codes.Count; i++)
        {
            yield return codes[i];
            if (i < start || i >= end || !codes[i].Calls(OrderGestureBlock.SetActionChannel)) continue;

            // Copy SetActionChannel's accepted result into the scope and leave the original on the stack for vanilla.
            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Call, record);
        }
    }

    [HarmonyPatch(typeof(OrderController), nameof(OrderController.PlayOrderGestures))]
    [HarmonyFinalizer]
    private static void PlayOrderGesturesFinalizer(IOrderScope __state, Exception __exception) =>
        __state?.Complete(__exception);

    private static void RecordAcceptance(bool accepted)
    {
        if (ContainerProvider.TryResolve<IOrderVoiceContext>(out var context))
            context.RecordAcceptance(accepted);
    }

    [HarmonyPatch]
    [HarmonyPatchCategory(MissionModule.AgentVoicePatchCategory)]
    private static class FormationSelection
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(OrderController), nameof(OrderController.PlayFormationSelectedGesture));
            yield return AccessTools.Method(typeof(OrderController), nameof(OrderController.SelectAllFormations),
                new[] { typeof(Agent), typeof(bool) });
        }

        [HarmonyPrefix]
        private static void Prefix(out IDisposable __state)
        {
            __state = ContainerProvider.TryResolve<IOrderVoiceContext>(out var context)
                ? context.BeginUncapturedScope()
                : null;
        }

        [HarmonyFinalizer]
        private static void Finalizer(IDisposable __state) => __state?.Dispose();
    }
}
