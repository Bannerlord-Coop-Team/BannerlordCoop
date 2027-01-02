using GameInterface.Services.MapEvents;
using HarmonyLib;
using SandBox;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>Delay vanilla's team changes and callback until the server has picked a starter.</summary>
[HarmonyPatch(typeof(MissionFightHandler))]
internal class LocationFightPatches
{
    internal static bool TryChallengeWithOpeningHit(ILocationFight fight, Agent attacker, Agent victim,
        Blow blow, AttackCollisionData collision)
    {
        if (blow.InflictedDamage <= 0 || attacker == null || attacker != Agent.Main || !attacker.IsHuman) return false;
        if (!victim.IsHuman || victim.IsEnemyOf(attacker)) return false;
        var alley = victim.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.MemberOfAlley;
        if (alley == null || Mission.Current.GetMissionBehavior<MissionAlleyHandler>() == null) return false;

        WeaponComponentData weapon = null;
        if (blow.IsMissile)
        {
            // OnAgentHit indexes the live missile table. Only the weapon survives admission.
            int index = blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex;
            if (Mission.Current._missilesDictionary.TryGetValue(index, out var missile))
                weapon = missile.Weapon.CurrentUsageItem;
            blow.WeaponRecord._isMissile = false;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
        }
        fight.Challenge(alley, () =>
        {
            if (victim._isDeleted || !victim.IsActive() || attacker != Agent.Main || !attacker.IsActive()) return;
            BattleSpawnGate.RunWithRoutedBlow(weapon, null, () => victim.RegisterBlow(blow, in collision));
        });
        return true;
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(MissionFightHandler.StartCustomFight))]
    private static bool StartCustomFightPrefix(MissionFightHandler __instance, List<Agent> playerSideAgents,
        List<Agent> opponentSideAgents, bool dropWeapons, bool isItemUseDisabled,
        MissionFightHandler.OnFightEndDelegate onFightEndDelegate, float minimumEndTime)
    {
        var fight = ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) ? registry.Current : null;
        if (fight == null || fight.Starting) return true;

        fight.Request(playerSideAgents, opponentSideAgents,
            finish => __instance.StartCustomFight(playerSideAgents, opponentSideAgents,
                dropWeapons, isItemUseDisabled, finish, minimumEndTime), onFightEndDelegate);
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch("IsAgentInteractionAllowed_AdditionalCondition")]
    private static void CanInteractPostfix(ref bool __result)
    {
        if (ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) && registry.Current?.Busy == true) __result = false;
    }
}
