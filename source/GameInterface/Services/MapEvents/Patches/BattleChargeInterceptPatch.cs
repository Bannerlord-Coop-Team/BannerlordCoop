using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Lets only the client driving a horse resolve its charge contacts. Other clients' copies of the horse collide too, and
/// the driver's routed blow already carries the hit, so a copy's own contact would damage twice.
/// </summary>
[HarmonyPatch(typeof(Mission), nameof(Mission.ChargeDamageCallback))]
internal class BattleChargeInterceptPatch
{
    // Routed blows enter at Agent.RegisterBlow and never pass through this callback.
    [HarmonyPrefix]
    private static bool Prefix(Agent attacker)
    {
        if (!BattleSpawnConfig.Enabled) return true;
        if (!BattleSpawnGate.IsCoopBattleActive) return true;

        return !IsDrivenRemotely(attacker);
    }

    // A ridden horse follows its rider's owner even when registered to someone else; a loose one follows its own registration.
    private static bool IsDrivenRemotely(Agent horse)
    {
        if (horse.RiderAgent is Agent rider && rider.IsActive())
            return rider.Controller == AgentControllerType.None;

        return BattleSpawnGate.MountAuthorityProbe?.Invoke(horse) == true;
    }
}
