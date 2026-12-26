using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Greys the options that take the party out of the battle while a winner waits for the server's loot and teammates still
/// fight the mission, because leaving would lose the loot. Once nobody is in the mission, leaving is allowed again, without
/// the loot.
/// </summary>
[HarmonyPatch]
internal class WonLootLeaveOptionsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_encounter_leave_on_condition)); // Leave...
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_army_on_condition)); // Abandon army.
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior),
            nameof(EncounterGameMenuBehavior.game_menu_sally_out_go_back_to_settlement_on_condition)); // Return to {SETTLEMENT}.
    }

    [HarmonyPostfix]
    private static void Postfix(MenuCallbackArgs __0)
    {
        if (PlayerEncounter.Current.WaitsForWonLoot())
            BattleModeEncounterOptionsPatch.GreyWhileMission(__0);
    }
}
