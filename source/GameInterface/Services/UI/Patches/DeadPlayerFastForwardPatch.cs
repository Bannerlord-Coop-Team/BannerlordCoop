using GameInterface.Localization;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using SandBox.ViewModelCollection;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.Patches;

/// <summary>
/// Keeps the native dead-player scoreboard from fast-forwarding live coop battles.
/// </summary>
[HarmonyPatch(typeof(SPScoreboardVM), nameof(SPScoreboardVM.ExecuteFastForwardAction))]
internal static class DeadPlayerFastForwardPatch
{
    [HarmonyPrefix]
    private static bool PreventCoopBattleFastForward(SPScoreboardVM __instance)
    {
        if (!BattleSpawnGate.IsCoopBattleActive || __instance.IsSimulation)
            return true;

        __instance.IsFastForwarding = false;
        var fastForwardDisabled = new TextObject("{=str_coop_battle_fast_forward_disabled}Fast forwarding is disabled during cooperative battles.");
        InformationText.Show(fastForwardDisabled);
        return false;
    }
}
