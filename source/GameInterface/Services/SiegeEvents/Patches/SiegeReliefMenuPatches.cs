using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.BesiegerCamps.Extensions;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace GameInterface.Services.SiegeEvents.Patches;

/// <summary>Disables the relief options during a player's siege battle, and sends attacks on a player's camp to the server.</summary>
[HarmonyPatch]
internal class SiegeReliefMenuPatches
{
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.attack_besieger_side_on_condition))]
    [HarmonyPostfix]
    private static void AttackConditionPostfix(MenuCallbackArgs args, bool __result) => DisableDuringBattle(args, __result);

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.break_in_to_help_defender_side_on_condition))]
    [HarmonyPostfix]
    private static void BreakInConditionPostfix(MenuCallbackArgs args, bool __result) => DisableDuringBattle(args, __result);

    private static void DisableDuringBattle(MenuCallbackArgs args, bool __result)
    {
        if (!__result || !args.IsEnabled) return;
        var settlement = Settlement.CurrentSettlement;
        var camp = settlement?.SiegeEvent?.BesiegerCamp;
        var battle = camp?.LeaderParty?.MapEvent ?? settlement?.Party?.MapEvent;
        if (battle == null || !battle.ContainsPlayerParty()) return;

        args.IsEnabled = false;
        args.Tooltip = new TextObject("{=str_coop_siege_relief_busy}Wait for the current siege battle to finish.");
    }

    // The same consequence also handles ordinary field and village encounters.
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_defenders_on_consequence))]
    [HarmonyPrefix]
    private static bool AttackCampPrefix(MenuCallbackArgs args)
    {
        if (ModInformation.IsServer || args?.MenuContext?.GameMenu?.StringId != "join_siege_event") return true;

        var settlement = Settlement.CurrentSettlement;
        var camp = settlement?.SiegeEvent?.BesiegerCamp;
        if (camp == null)
        {
            MessageBroker.Instance.Publish(null, new ShowLocalizedInformation(SiegeTexts.SiegeChanged));
            return false;
        }
        if (!camp.HasPlayer()) return true;

        MessageBroker.Instance.Publish(null, new CampAssaultAttempted(MobileParty.MainParty, settlement));
        return false;
    }
}
