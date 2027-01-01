using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.AutoSync;

/// <summary>Detour these field writers before patched callers can inline them and bypass AutoSync.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_STATIC_FIXES_CATEGORY)]
[HarmonyPatch]
internal static class AutoSyncFieldWriterPatches
{
    private static IEnumerable<MethodBase> TargetMethods() => new MethodBase[]
    {
        AccessTools.DeclaredMethod(typeof(Kingdom), nameof(Kingdom.DeactivateKingdom)),
        AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.DisableAi)),
        AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.DisableForHours)),
        AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.EnableAi)),
    };

    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}
