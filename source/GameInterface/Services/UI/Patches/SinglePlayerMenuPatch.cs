using GameInterface.Services.GameDebug.Handlers;
using HarmonyLib;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade.ViewModelCollection.InitialMenu;

namespace GameInterface.Services.UI.Patches;

/// <summary>Stops single-player campaigns from starting with the co-op client save block still installed.</summary>
[HarmonyPatch(typeof(InitialMenuOptionVM), nameof(InitialMenuOptionVM.ExecuteAction))]
[HarmonyPatchCategory(GameInterface.HARMONY_UI_LOADING_CATEGORY)]
internal static class SinglePlayerMenuPatch
{
    [HarmonyPrefix]
    private static bool Prefix(InitialMenuOptionVM __instance)
    {
        // A join can install the patches and fail before the campaign starts.
        if (!ShouldBlock(__instance.InitialStateOption.Id, Harmony.HasAnyPatches(GameInterfaceModule.HarmonyId))) return true;

        PopupMessageHandler.ShowPopup(new TextObject("{=str_coop_menu_restart_single_player}Please restart Bannerlord before playing single player. Co-op changes stay active until you restart and would prevent you from saving.").ToString());
        return false;
    }

    internal static bool ShouldBlock(string optionId, bool coopPatchesInstalled) =>
        coopPatchesInstalled && optionId is "ContinueCampaign" or "CampaignResumeGame" or "StoryModeNewGame" or "SandBoxNewGame";
}
