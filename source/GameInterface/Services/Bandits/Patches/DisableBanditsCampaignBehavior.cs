using Common;
using GameInterface.Configuration;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace GameInterface.Services.Bandits.Patches;

[HarmonyPatch(typeof(BanditSpawnCampaignBehavior))]
internal class DisableBanditsCampaignBehavior
{
    [HarmonyPatch(nameof(BanditSpawnCampaignBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;
}

[HarmonyPatch(typeof(BanditSpawnCampaignBehavior))]
internal class BanditSpawnCampaignBehaviorPatches
{
    [HarmonyPatch(nameof(BanditSpawnCampaignBehavior.GetCurrentLimitForLooters))]
    [HarmonyPostfix]
    public static void GetCurrentLimitForLootersPostfix(ref int __result)
    {
        // Use default if provided with a negative value
        var multiplier = 1f;
        if (ModConfigProvider.ModOptions.MaximumLootersMultiplier >= ModOptionsData.MinimumLooterMultiplier)
            multiplier = ModConfigProvider.ModOptions.MaximumLootersMultiplier;

        __result = (int)(__result * multiplier);
    }

    [HarmonyPatch(nameof(BanditSpawnCampaignBehavior._numberOfMaxBanditCountPerClanHideout), MethodType.Getter)]
    [HarmonyPostfix]
    public static void NumberOfMaxBanditCountPerClanHideoutGetterPostfix(ref int __result)
    {
        // Use default if provided with a negative value
        var multiplier = 1f;
        if (ModConfigProvider.ModOptions.MaximumLootersMultiplier >= ModOptionsData.MinimumLooterMultiplier)
            multiplier = ModConfigProvider.ModOptions.MaximumLootersMultiplier;

        __result = (int)(__result * multiplier);
    }

    [HarmonyPatch(nameof(BanditSpawnCampaignBehavior._numberOfMinimumBanditPartiesInAHideoutToInfestIt), MethodType.Getter)]
    [HarmonyPostfix]
    public static void NumberOfMinimumBanditPartiesInAHideoutToInfestItGetterPostfix(ref float __result)
    {
        // Use default if provided with a negative value
        var multiplier = 1f;
        if (ModConfigProvider.ModOptions.MaximumLootersMultiplier >= ModOptionsData.MinimumLooterMultiplier)
            multiplier = ModConfigProvider.ModOptions.MaximumLootersMultiplier;

        __result *= multiplier;
    }
}
