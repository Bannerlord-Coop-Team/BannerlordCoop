using HarmonyLib;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>Delay vanilla's team changes and callback until the server has picked a starter.</summary>
[HarmonyPatch(typeof(MissionFightHandler))]
internal class LocationFightPatches
{
    internal static ILocationFight Current => Mission.Current?.MissionBehaviors
        ?.OfType<ILocationFightSource>().FirstOrDefault()?.Fight;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(MissionFightHandler.StartCustomFight))]
    private static bool StartCustomFightPrefix(MissionFightHandler __instance, List<Agent> playerSideAgents,
        List<Agent> opponentSideAgents, bool dropWeapons, bool isItemUseDisabled,
        MissionFightHandler.OnFightEndDelegate onFightEndDelegate, float minimumEndTime)
    {
        var fight = Current;
        if (fight == null || fight.Starting) return true;

        if (!fight.Busy && !__instance.IsThereActiveFight())
            fight.Request(playerSideAgents, opponentSideAgents,
                finish => __instance.StartCustomFight(playerSideAgents, opponentSideAgents,
                    dropWeapons, isItemUseDisabled, finish, minimumEndTime), onFightEndDelegate);
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch("IsAgentInteractionAllowed_AdditionalCondition")]
    private static void CanInteractPostfix(ref bool __result)
    {
        if (Current?.Busy == true) __result = false;
    }
}
