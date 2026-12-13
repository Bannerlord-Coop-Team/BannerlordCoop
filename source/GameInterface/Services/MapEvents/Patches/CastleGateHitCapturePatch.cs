using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Reports the damage vanilla accepted from a battering ram or an agent's melee weapon.
/// </summary>
[HarmonyPatch(typeof(CastleGate), "OnHitTaken")]
internal static class CastleGateHitCapturePatch
{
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
