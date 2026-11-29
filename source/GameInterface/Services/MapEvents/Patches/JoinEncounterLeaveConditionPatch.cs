using Common;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Disables join_encounter leave options on a client while a join request for that battle awaits the server reply.
/// </summary>
[HarmonyPatch]
internal class JoinEncounterLeaveConditionPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_leave_no_army_on_condition));
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_leave_on_condition));
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_abandon_army_on_condition));
    }

    [HarmonyPostfix]
    private static void Postfix(MenuCallbackArgs args, ref bool __result)
    {
        if (ModInformation.IsServer || !__result) return;

        // Vanilla Leave would finish an encounter whose battle the party has not joined yet.
        if (!JoinEncounterConditionPatch.IsJoinPendingForEncounter()) return;
        JoinEncounterConditionPatch.DisableWhileWaiting(args);
        __result = false;
    }
}
