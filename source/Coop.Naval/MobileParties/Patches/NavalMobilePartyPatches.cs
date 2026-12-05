using Common;
using GameInterface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Naval.MobileParties.Patches;

/// <summary>
/// Set of patches for MobileParty that are specific to the NavalDLC
/// </summary>
[HarmonyPatch(typeof(MobileParty))]
internal class NavalMobilePartyPatches
{
    [HarmonyPatch(nameof(MobileParty.IsCurrentlyAtSea), MethodType.Setter)]
    [HarmonyPrefix]
    public static void IsCurrentlyAtSeaPrefix(MobileParty __instance, out bool __state)
    {
        __state = __instance.IsCurrentlyAtSea;
    }

    /// <summary>
    /// Used to clear stale naval party visuals when disembarking
    /// </summary>
    [HarmonyPatch(nameof(MobileParty.IsCurrentlyAtSea), MethodType.Setter)]
    [HarmonyPostfix]
    public static void IsCurrentlyAtSeaSetterPostfix(MobileParty __instance, bool __state)
    {
        if (ModInformation.IsServer) return;

        if (!__state || __instance.IsCurrentlyAtSea || __instance.Ships.Count == 0) return;

        if (!ContainerProvider.TryResolve<INavalMobilePartyVisualInterface>(out var navalMobilePartyVisualInterface)) return;
        if (!navalMobilePartyVisualInterface.TryGetNavalVisual(__instance, out var visual)) return;

        visual.ClearVisualMemory();
    }
}
