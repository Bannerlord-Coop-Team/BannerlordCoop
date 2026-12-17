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

        AgentControllerType? riderController = attacker.RiderAgent is Agent rider && rider.IsActive()
            ? rider.Controller
            : null;
        bool? remoteOwner = riderController.HasValue ? null : BattleSpawnGate.MountAuthorityProbe?.Invoke(attacker);
        return !IsDrivenRemotely(riderController, remoteOwner);
    }

    // An active rider takes precedence over the horse's registration.
    // A loose horse follows its registered owner. An unregistered one resolves locally.
    internal static bool IsDrivenRemotely(AgentControllerType? activeRiderController, bool? horseOwnedRemotely)
    {
        if (activeRiderController.HasValue)
            return activeRiderController == AgentControllerType.None;

        return horseOwnedRemotely == true;
    }
}
