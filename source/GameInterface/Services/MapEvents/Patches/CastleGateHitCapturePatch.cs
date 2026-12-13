using Common.Messaging;
using Common.Util;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Reports the damage vanilla accepted from a battering ram or an agent's melee weapon.
/// </summary>
[HarmonyPatch]
internal static class CastleGateHitCapturePatch
{
    [HarmonyPatch(typeof(DestructableComponent), nameof(DestructableComponent.OnHit))]
    [HarmonyPrefix]
    private static bool OnHitPrefix(DestructableComponent __instance, Agent attackerAgent, int inflictedDamage, in MissionWeapon weapon,
        ScriptComponentBehavior attackerScriptComponentBehavior, ref bool reportDamage, ref float modifiedDamage,
        ref float fireDamage, ref float modifiedFireDamage, ref bool __result)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive || AllowedThread.IsThisThreadAllowed() ||
            Mission.Current?.IsSiegeBattle != true || attackerScriptComponentBehavior != null || attackerAgent == null ||
            weapon.CurrentUsageItem?.IsMeleeWeapon != true || attackerAgent.Controller != AgentControllerType.None)
            return true;

        var entity = __instance.GameEntity;
        if (!entity.IsValid || !entity.HasScriptOfType<CastleGate>()) return true;

        // A puppet swing can collide locally too. Its owner forwards the accepted hit to the battle host.
        reportDamage = false;
        modifiedDamage = inflictedDamage;
        fireDamage = -1f;
        modifiedFireDamage = -1f;
        __result = __instance.IsDisabled || !__instance.PassHitOnToParent;
        return false;
    }

    [HarmonyPatch(typeof(CastleGate), "OnHitTaken")]
    [HarmonyPostfix]
    private static void Postfix(CastleGate __instance, Agent hitterAgent, in MissionWeapon weapon,
        ScriptComponentBehavior attackerScriptComponentBehavior, int inflictedDamage)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive) return;

        if (attackerScriptComponentBehavior is BatteringRam ram)
        {
            if (!SiegeMissionAuthorityGate.IsMachineSimulatedLocally(ram.Id.Id)) return;
            MessageBroker.Instance.Publish(__instance, new GateHitByRam(__instance, ram, inflictedDamage));
        }
        else if (attackerScriptComponentBehavior == null && hitterAgent != null &&
                 weapon.CurrentUsageItem?.IsMeleeWeapon == true)
        {
            MessageBroker.Instance.Publish(__instance, new GateHitByWeapon(__instance, hitterAgent, weapon, inflictedDamage));
        }
    }
}
