using Common;
using Coop.Naval.PartyVisuals.Interfaces;
using GameInterface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Naval.PartyVisuals.Patches;

/// <summary>
/// Clears stale naval party visuals that could otherwise be duplicated after landing in a village.
/// </summary>
[HarmonyPatch(typeof(MobileParty))]
[HarmonyPatchCategory(GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY)]
internal class NavalPartyVisualLandingPatches
{
    [HarmonyPatch(nameof(MobileParty.IsCurrentlyAtSea), MethodType.Setter)]
    [HarmonyPrefix]
    public static void IsCurrentlyAtSeaPrefix(MobileParty __instance, out bool __state)
    {
        __state = __instance.IsCurrentlyAtSea;
    }

    [HarmonyPatch(nameof(MobileParty.IsCurrentlyAtSea), MethodType.Setter)]
    [HarmonyPostfix]
    public static void IsCurrentlyAtSeaSetterPostfix(MobileParty __instance, bool __state)
    {
        if (ModInformation.IsServer) return;

        var landedWithShips = __state && !__instance.IsCurrentlyAtSea && __instance.Ships.Count > 0;
        if (!landedWithShips) return;

        if (!ContainerProvider.TryResolve<INavalMobilePartyVisualInterface>(out var navalMobilePartyVisualInterface)) return;
        if (!navalMobilePartyVisualInterface.TryGetNavalVisual(__instance, out var visual)) return;

        visual.ClearVisualMemory();
    }
}
