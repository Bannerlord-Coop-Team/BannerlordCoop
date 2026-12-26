using HarmonyLib;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Observes actual nonlethal losses, including damage outside the routed blow path.</summary>
[HarmonyPatchCategory(MissionModule.ArmyPatchCategory)]
[HarmonyPatch]
internal static class ArmyHealthPatches
{
    [HarmonyPrefix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void BeforeHealthChange(Agent __instance, out float __state) => __state = __instance.Health;

    [HarmonyPostfix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void HealthChanged(Agent __instance, float __state)
    {
        if (__instance.Health > 0 && __instance.Health < __state)
            Mission.Current?.GetMissionBehavior<CoopBattleController>()?.ArmyHealth.SendHealth(__instance, __state - __instance.Health);
    }
}
