using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

[HarmonyPatch(typeof(Agent), nameof(Agent.Formation), MethodType.Setter)]
internal class BattleAgentFormationChangedPatch
{
    [HarmonyPrefix]
    private static void Prefix(Agent __instance, out Formation __state)
    {
        __state = __instance.Formation;
    }

    [HarmonyPostfix]
    private static void Postfix(Agent __instance, Formation __state)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive
            || BattleSpawnGate.SuppressCapture || __state == __instance.Formation) return;

        MessageBroker.Instance.Publish(__instance, new BattleAgentFormationChanged(__instance)
        {
            ReplicatedByFleeing = __instance.Formation == null && BattleSpawnGate.SuppressedFleeingClear == __instance,
        });
    }
}

/// <summary>Scopes the owner's report to the native mission callback that issued it.</summary>
[HarmonyPatch(typeof(Mission), nameof(Mission.OnAgentFleeing))]
internal class BattleFleeingReportScopePatch
{
    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix(Agent agent, out (Agent Agent, bool Sent) __state)
    {
        __state = BattleSpawnGate.FleeingReport;
        BattleSpawnGate.FleeingReport = (agent, false);
    }

    [HarmonyFinalizer]
    private static void Finalizer((Agent Agent, bool Sent) __state) => BattleSpawnGate.FleeingReport = __state;
}

/// <summary>Suppresses the formation clear only while vanilla applies the reported panic.</summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.OnFleeing))]
internal class BattleFleeingFormationCapturePatch
{
    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix(Agent __instance, out Agent __state)
    {
        __state = BattleSpawnGate.SuppressedFleeingClear;
        var (agent, sent) = BattleSpawnGate.FleeingReport;
        BattleSpawnGate.SuppressedFleeingClear = sent && agent == __instance ? agent : null;
    }

    [HarmonyFinalizer]
    private static void Finalizer(Agent __state) => BattleSpawnGate.SuppressedFleeingClear = __state;
}
