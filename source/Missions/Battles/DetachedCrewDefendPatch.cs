using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Vanilla drops the auto-attach flag for a siege machine's AI crew member that no longer belongs to the machine's
/// detachment, but keeps the defend flag, which then looks the missing detachment up and crashes the mission tick (#5171).
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.StopUsingGameObjectAux))]
[HarmonyPatchCategory(MissionModule.PilotSeatPatchCategory)]
internal class DetachedCrewDefendPatch
{
    // Drops the defend flag in the same case vanilla drops auto-attach: the agent has no machine to defend for.
    private static void Prefix(Agent __instance, ref Agent.StopUsingGameObjectFlags flags)
    {
        if (__instance.Controller == AgentControllerType.AI && __instance.IsDetachableFromFormation &&
            __instance.Formation != null && __instance.Detachment is UsableMachine) return;

        flags &= ~Agent.StopUsingGameObjectFlags.DefendAfterStoppingUsingGameObject;
    }
}
