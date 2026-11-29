using Common;
using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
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
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_abandon_army_on_condition));
    }

    [HarmonyPostfix]
    private static void Postfix(MenuCallbackArgs args, bool __result)
    {
        if (ModInformation.IsServer || !__result) return;

        var encounter = PlayerEncounter.Current;
        // Match the encounter's stored battle first so detaching the encountered party cannot re-enable Leave while a join waits.
        var battle = encounter?._mapEvent ?? encounter.GetEncounteredBattleOrNull();
        JoinEncounterConditionPatch.DisableIfWaiting(args, (tracker, party) => tracker.IsWaitingFor(party, battle));
    }
}
