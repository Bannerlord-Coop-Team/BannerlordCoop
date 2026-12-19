using HarmonyLib;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.PartyBases.Patches;


[HarmonyPatch(typeof(PartyBase))]
internal class PartyBaseRobustnessPatches
{

    // Saves written while the join package left _ships null need this repair because inlined Ships calls skip the getter postfix.
    [HarmonyPatch("OnLoad")]
    [HarmonyPostfix]
    private static void OnLoadPostfix(PartyBase __instance)
    {
        __instance._ships ??= new MBList<Ship>();
    }

    [HarmonyPatch(nameof(PartyBase.Ships), MethodType.Getter)]
    [HarmonyPostfix]
    private static void Postfix(ref PartyBase __instance, ref MBReadOnlyList<Ship> __result)
    {
        if (__result is null)
        {
            __instance._ships = new MBList<Ship>();
            __result = __instance._ships;
        }
    }
}
