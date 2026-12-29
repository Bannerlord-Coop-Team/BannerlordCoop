using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Patches;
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
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.SiegeEvents.Patches;

/// <summary>Routes a relief party to the camp without opening a player interaction with its leader.</summary>
[HarmonyPatch]
internal class SiegeReliefMenuPatches
{
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.attack_besieger_side_on_condition))]
    [HarmonyPostfix]
    private static void AttackConditionPostfix(MenuCallbackArgs args, bool __result)
    {
        if (__result) CheckActiveBattle(args, breakIn: false);
    }

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.break_in_to_help_defender_side_on_condition))]
    [HarmonyPostfix]
    private static void BreakInConditionPostfix(MenuCallbackArgs args, bool __result)
    {
        if (__result) CheckActiveBattle(args, breakIn: true);
    }

    internal static MapEvent ActiveBattle => Settlement.CurrentSettlement?.Party?.MapEvent ??
        Settlement.CurrentSettlement?.SiegeEvent?.BesiegerCamp?.LeaderParty?.MapEvent;

    internal static void CheckActiveBattle(MenuCallbackArgs args, bool breakIn)
    {
        if (ModInformation.IsServer || !args.IsEnabled) return;
        JoinEncounterConditionPatch.DisableIfMainPartyJoinIsPending(args);
        var battle = ActiveBattle;
        if (!args.IsEnabled || battle == null || !battle.ContainsPlayerParty()) return;

        if (!battle.CanJoinSiegeFromMap())
        {
            args.IsEnabled = false;
            args.Tooltip = new TextObject("{=str_coop_siege_relief_busy}Wait for the current siege battle to finish.");
        }
        else if (breakIn)
        {
            args.IsEnabled = false;
            args.Tooltip = new TextObject("{=str_coop_siege_relief_join}The battle has started. Assault the siege camp to join the defenders outside.");
        }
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
        var battle = ActiveBattle;
        if (battle != null && battle.ContainsPlayerParty())
        {
            var side = battle.CampSide() == BattleSideEnum.Attacker ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
            return SiegeEntryFlowPatches.JoinBattle(battle, side);
        }
        if (!HasPlayer(camp)) return true;
        if (battle != null) return false;

        MessageBroker.Instance.Publish(null, new AssaultSiegeAttempted(MobileParty.MainParty, settlement, attackCamp: true));
        return false;
    }

    // Vanilla switches the walls event to SiegeOutside when a defender joins from the map.
    // That would start a field mission for one party and change the result of the walls assault.
    [HarmonyPatch(typeof(SiegeAssaultEventComponent), nameof(SiegeAssaultEventComponent.OnAddInvolvedParty))]
    [HarmonyPrefix]
    private static bool KeepWallsBattlePrefix(SiegeAssaultEventComponent __instance, MapEventParty party, BattleSideEnum side) =>
        side != BattleSideEnum.Defender || party.Party.MobileParty == null ||
        (!party.Party.IsPlayerParty() && !__instance.MapEvent.ContainsPlayerParty());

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
