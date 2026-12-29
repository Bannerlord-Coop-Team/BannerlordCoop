using Common.Messaging;
#if DEBUG
using GameInterface.Services.GameMenus.Patches;
#endif
using GameInterface.Services.MobileParties.Messages.Behavior;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Patches;

/// <summary>
/// Patches for player pressing the leave settlement button.
/// Allows calling the functionality separately from the button press.
/// </summary>
[HarmonyPatch]
internal class PlayerLeaveSettlementPatch
{
    static IEnumerable<MethodBase> TargetMethods() => new MethodInfo[]
    {
        typeof(PlayerTownVisitCampaignBehavior).GetMethod("game_menu_settlement_leave_on_consequence", BindingFlags.NonPublic | BindingFlags.Static),
        typeof(EncounterGameMenuBehavior).GetMethod("game_menu_castle_outside_leave_on_consequence", BindingFlags.NonPublic | BindingFlags.Instance),
        typeof(EncounterGameMenuBehavior).GetMethod("army_encounter_leave_on_consequence", BindingFlags.NonPublic | BindingFlags.Instance),
        typeof(HideoutCampaignBehavior).GetMethod("game_menu_hideout_leave_on_consequence", BindingFlags.NonPublic | BindingFlags.Instance),
        // A client cant finish its hideout raid locally, so the send troops menus leave through the server too.
        AccessTools.Method(typeof(HideoutCampaignBehavior), nameof(HideoutCampaignBehavior.hideout_send_troops_wait_leave_on_consequence)),
        AccessTools.Method(typeof(HideoutCampaignBehavior), nameof(HideoutCampaignBehavior.hideout_send_troops_result_success_consequence)),
        AccessTools.Method(typeof(HideoutCampaignBehavior), nameof(HideoutCampaignBehavior.hideout_send_troops_result_failure_consequence)),
        typeof(VillageHostileActionCampaignBehavior).GetMethod("village_looted_leave_on_consequence", BindingFlags.NonPublic | BindingFlags.Static),
    };

    private static bool Prefix() => RequestLeave();

    internal static void LeaveQuestVillage()
    {
        var party = MobileParty.MainParty;
        if (!PlayerEncounter.InsideSettlement || !party.CurrentSettlement.IsVillage ||
            party.AttachedTo != null || party.MapEvent != null)
        {
            PlayerEncounter.Finish(forcePlayerOutFromSettlement: false);
            return;
        }

        // Quest replay runs under AllowedThread, so neither Finish nor the movement patches send the hold.
        party.SetMoveModeHold();
        party.SetNavigationModeHold();
        MessageBroker.Instance.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));

        // The menu can tick again after its quest is gone. Close it now and let the leave reply finish the encounter.
        GameMenu.ExitToLast();
        RequestLeave();
    }

    internal static bool RequestLeave()
    {
        var party = MobileParty.MainParty;

        var message = new EndSettlementEncounterAttempted(party);

        MessageBroker.Instance.Publish(party, message);

        return false;
    }
}

/// <summary>
/// Leaves a town or castle through the server from the slink away menu a war or a severe crime rating opens.
/// </summary>
[HarmonyPatch(typeof(EncounterGameMenuBehavior))]
internal class PlayerSlinkAwayLeavePatch
{
    [HarmonyPatch(nameof(EncounterGameMenuBehavior.game_menu_fortification_high_crime_rating_continue_on_consequence))]
    [HarmonyPrefix]
    public static bool Prefix()
    {
        // Vanilla's Finish keeps a party attached to an army with its leader, so that one only closes its menu locally
        if (MobileParty.MainParty.AttachedTo != null) return true;

        return PlayerLeaveSettlementPatch.RequestLeave();
    }
}

[HarmonyPatch(typeof(PlayerTownVisitCampaignBehavior))]
[HarmonyPatchCategory(GameInterface.HARMONY_NAVAL_CATEGORY)]
internal class PlayerVillageLandSeaLeavePatch
{
    [HarmonyPatch(nameof(PlayerTownVisitCampaignBehavior.game_menu_set_sail_leave_on_consequence))]
    [HarmonyPrefix]
    public static bool SetSailPrefix() => RequestLeave(SettlementLeaveType.SetSail);

    // v1.5 shares these two between the castle and village menus.
    // Anchoring the fleet at the settlement only works on the server, so the whole disembark goes through it
    [HarmonyPatch(nameof(PlayerTownVisitCampaignBehavior.game_menu_disembark_on_consequence))]
    [HarmonyPrefix]
    public static bool DisembarkPrefix() => RequestLeave(SettlementLeaveType.Disembark);

    private static bool RequestLeave(SettlementLeaveType leaveType)
    {
        var party = MobileParty.MainParty;

        MessageBroker.Instance.Publish(party, new EndSettlementEncounterAttempted(party, leaveType));

        return false;
    }
}

[HarmonyPatch(typeof(EncounterGameMenuBehavior))]
[HarmonyPatchCategory(GameInterface.HARMONY_NAVAL_CATEGORY)]
internal class PlayerNavalTownLeavePatch
{
    [HarmonyPatch(nameof(EncounterGameMenuBehavior.game_menu_town_naval_outside_leave_on_consequence))]
    [HarmonyPrefix]
    public static bool Prefix()
    {
        var party = MobileParty.MainParty;

        MessageBroker.Instance.Publish(party, new EndSettlementEncounterAttempted(party, SettlementLeaveType.SetSail));

        return false;
    }
}

[HarmonyPatch(typeof(RetirementCampaignBehavior))]
internal class PlayerLeaveRetirementSettlementPatch
{
    [HarmonyPatch(nameof(RetirementCampaignBehavior.retirement_menu_on_leave))]
    [HarmonyPrefix]
    public static bool Prefix() => PlayerLeaveSettlementPatch.RequestLeave();
}

[HarmonyPatch(
    typeof(EncounterGameMenuBehavior),
    nameof(EncounterGameMenuBehavior.break_in_leave_consequence))]
internal class PlayerLeaveSiegeEncounterPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        var party = MobileParty.MainParty;
        bool shouldRequestLeave = ShouldRequestLeave(party);
#if DEBUG
        SiegeEncounterMenuTrace.LogLeaveRoute(party, shouldRequestLeave);
#endif
        if (!shouldRequestLeave)
        {
            // Vanilla clears siege and army state after Finish returns. Hold first so ExitToLast
            // cannot recreate the encounter while that state is still active.
            party?.SetMoveModeHold();
            return true;
        }

        return PlayerLeaveSettlementPatch.RequestLeave();
    }

    internal static bool ShouldRequestLeave(MobileParty party) =>
        party != null &&
        party.SiegeEvent == null &&
        (party.Army == null || party.Army.LeaderParty == party);
}
