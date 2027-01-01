using Common;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Hides the join_encounter and join_siege_event leave options on a client while a join request for that battle awaits the server reply.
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
    private static void Postfix(ref bool __result)
    {
        if (ModInformation.IsServer || !__result) return;

        // Vanilla Leave would finish an encounter whose battle the party has not joined yet.
        if (!ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var requests)) return;
        if (requests.IsPendingForBattleOf(PartyBase.MainParty, PlayerEncounter.Current)) __result = false;
    }
}
