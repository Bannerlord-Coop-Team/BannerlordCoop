using Common.Messaging;
using Common.Util;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

[HarmonyPatch(typeof(DestructableComponent), nameof(DestructableComponent.OnHit))]
internal static class CastleGateMeleeHitPatch
{
    private static bool Prefix(DestructableComponent __instance, Agent attackerAgent, int inflictedDamage, in MissionWeapon weapon,
        ScriptComponentBehavior attackerScriptComponentBehavior, ref bool reportDamage, ref float modifiedDamage,
        ref float fireDamage, ref float modifiedFireDamage, ref bool __result)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive || AllowedThread.IsThisThreadAllowed() ||
            Mission.Current?.IsSiegeBattle != true) return true;

        if (attackerScriptComponentBehavior != null || attackerAgent == null ||
            weapon.CurrentUsageItem?.IsMeleeWeapon != true) return true;

        bool isPuppetMeleeSwing = attackerAgent.Controller == AgentControllerType.None;
        bool isLocalHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        if (isLocalHost && !isPuppetMeleeSwing) return true;

        var entity = __instance.GameEntity;
        if (!entity.IsValid) return true;
        var gate = entity.GetFirstScriptOfType<CastleGate>();
        if (gate == null || gate.DestructionComponent != __instance) return true;

        // The battle host checks the gate's state and applies damage through vanilla.
        if (!isPuppetMeleeSwing)
            MessageBroker.Instance.Publish(gate, new GateHitByWeapon(gate, attackerAgent, weapon, inflictedDamage));

        // Answer as vanilla OnHit answers a hit that deals no damage.
        reportDamage = false;
        modifiedDamage = inflictedDamage;
        fireDamage = -1f;
        modifiedFireDamage = -1f;
        __result = __instance.IsDisabled || !__instance.PassHitOnToParent;
        return false;
    }
}
