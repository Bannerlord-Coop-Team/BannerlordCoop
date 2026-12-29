using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Localization;

namespace GameInterface.Services.SiegeEvents.Patches;

/// <summary>Routes a relief party to the camp without opening a player interaction with its leader.</summary>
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
        if (camp == null) return false;
        if (!HasPlayer(camp)) return true;

        MessageBroker.Instance.Publish(null, new AssaultSiegeAttempted(MobileParty.MainParty, settlement, attackCamp: true));
        return false;
    }

    // Vanilla puts additional besiegers on the relief side first, then moves them back.
    // Those two adds would replicate two memberships. Attached parties follow the leader's setter.
    [HarmonyPatch(typeof(SiegeOutsideEventComponent), nameof(SiegeOutsideEventComponent.AddMapEventParties))]
    [HarmonyPrefix]
    private static bool AddCampPartiesPrefix(SiegeOutsideEventComponent __instance)
    {
        var camp = __instance.MapEventSettlement.SiegeEvent.BesiegerCamp;
        if (ModInformation.IsClient || !HasPlayer(camp)) return true;

        foreach (var party in camp.GetInvolvedPartiesForEventType(MapEvent.BattleTypes.SiegeOutside))
        {
            if (party.MapEventSide == null && party.MobileParty.AttachedTo == null)
                party.MapEventSide = __instance.MapEvent.DefenderSide;
        }

        return false;
    }

    private static bool HasPlayer(BesiegerCamp camp) =>
        camp.GetInvolvedPartiesForEventType().Any(party => party.IsPlayerParty());
}
