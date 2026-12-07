using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>Reports the native clear after the formation setter has published its change.</summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.OnFleeing))]
internal class BattleAgentFleeingFormationClearedPatch
{
    // Read the entry formation before a replacement prefix performs the clear.
    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix(Agent __instance, out bool __state) => __state = __instance.Formation != null;

    [HarmonyPostfix]
    private static void Postfix(Agent __instance, bool __state)
    {
        bool clearedFormation = __state && __instance.Formation == null;
        if (!clearedFormation) return;
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive || BattleSpawnGate.SuppressCapture) return;

        MessageBroker.Instance.Publish(__instance, new BattleAgentFleeingFormationCleared(__instance));
    }
}
