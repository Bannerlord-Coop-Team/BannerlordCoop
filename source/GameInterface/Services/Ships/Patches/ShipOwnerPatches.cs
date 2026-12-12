using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Ships.Patches;

// A client gets ship owners through AutoSync on this setter, which skips the visual refresh ChangeShipOwnerAction does on the server.
[HarmonyPatch(typeof(Ship))]
[HarmonyPatchCategory(GameInterface.HARMONY_NAVAL_CATEGORY)]
internal class ShipOwnerPatches
{
    [HarmonyPatch(nameof(Ship.Owner), MethodType.Setter)]
    [HarmonyPrefix]
    public static void OwnerSetterPrefix(Ship __instance, out PartyBase __state)
    {
        __state = __instance.Owner;
    }

    // Both parties' flagships can change, so both map visuals rebuild their ships.
    [HarmonyPatch(nameof(Ship.Owner), MethodType.Setter)]
    [HarmonyPostfix]
    public static void OwnerSetterPostfix(Ship __instance, PartyBase __state)
    {
        if (ModInformation.IsServer || __state == __instance.Owner) return;

        __state?.MobileParty?.SetNavalVisualAsDirty();
        __instance.Owner?.MobileParty?.SetNavalVisualAsDirty();
    }
}
