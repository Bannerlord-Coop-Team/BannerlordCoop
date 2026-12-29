using Common.Util;
using GameInterface.Extentions;
using GameInterface.Services.Clans.Extensions;
using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Heroes.Patches
{
    /// <summary>
    /// Patch for Hero class methods.
    /// </summary>
    [HarmonyPatch(typeof(Hero))]
    public class HeroPatches
    {
        /// <summary>
        /// Patch for determining whether a Hero is a player's hero or not.
        /// </summary>
        /// <param name="__instance">hero instance</param>
        /// <param name="__result">result</param>
        /// <returns></returns>
        [HarmonyPrefix]
        [HarmonyPatch(nameof(Hero.IsHumanPlayerCharacter),MethodType.Getter)]
        private static bool IsHumanPlayerCharacterPrefix(Hero __instance, ref bool __result)
        {
            __result = Campaign.Current.CampaignObjectManager.GetPlayerMobileParties().Any(party => party.LeaderHero == __instance);
            return false;
        }

        [HarmonyPatch("OnLoad")]
        [HarmonyPostfix]
        private static void OnLoadPostfix(Hero __instance)
        {
            if (!ContainerProvider.TryResolve<IDeadHeroCaptivityRepairer>(out var repairer)) return;

            repairer.TryRestoreDeadState(__instance);
        }
    }

    /// <summary>
    /// Patch before EndCaptivityAction.ApplyInternal can inline the single-player clan check
    /// when deciding whether a released prisoner becomes a fugitive.
    /// </summary>
    [HarmonyPatchCategory(GameInterface.HARMONY_STATIC_FIXES_CATEGORY)]
    [HarmonyPatch(typeof(Hero), nameof(Hero.IsPlayerCompanion), MethodType.Getter)]
    internal static class HeroIsPlayerCompanionPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Hero __instance, ref bool __result)
        {
            __result = __instance.CompanionOf != null && __instance.CompanionOf.IsPlayerClan();
            return false;
        }
    }
}
