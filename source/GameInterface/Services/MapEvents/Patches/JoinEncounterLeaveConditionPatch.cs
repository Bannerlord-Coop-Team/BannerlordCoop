using Common;
using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;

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

        var mainParty = PartyBase.MainParty;
        if (mainParty == null || !ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var joinRequests)) return;

        var battle = PlayerEncounter.Current.GetEncounteredBattleOrNull();
        if (joinRequests.IsWaitingFor(mainParty, battle))
        {
            args.IsEnabled = false;
            args.Tooltip = BattleJoinRequestTracker.PendingTooltip;
        }
    }
}
