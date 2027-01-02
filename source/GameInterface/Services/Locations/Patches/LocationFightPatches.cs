using HarmonyLib;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>Delay vanilla's team changes and callback until the server has picked a starter.</summary>
[HarmonyPatch(typeof(MissionFightHandler))]
internal class LocationFightPatches
{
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
