using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;

namespace GameInterface.Services.CampaignService.Patches;

[HarmonyPatch(typeof(CampaignCheats))]
internal class CheatsOnClientsPatch
{
    private static TextObject CheatsDisabledText => new TextObject("{=str_coop_campaign_cheats_disabled_on_clients}Cheats are disabled on clients. " +
        "Run on the server instead.");

    [HarmonyPatch(nameof(CampaignCheats.CheckCheatUsage))]
    [HarmonyPrefix]
    public static bool CheckCheatUsagePrefix(ref string ErrorType)
    {
        // Server guard to prevent clients using basegame's cheats
        if (ModInformation.IsClient)
        {
            ErrorType = CheatsDisabledText.ToString();
            return false;
        }

        return true;
    }
}
