using Common.Logging;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.PlayerCaptivityService.Patches;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

/// <summary>
/// Patch for Joining army through the EncounterGameMenu
/// Can instantly call AddPartyToMergedParties since,
/// the player stays near the leaderparty
/// </summary>
namespace GameInterface.Services.Armies.Patches;

[HarmonyPatch]
internal class ArmyDialogPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerStartCaptivityPatches>();
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_army_join_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefix(EncounterGameMenuBehavior __instance, MenuCallbackArgs args)
    {
        // The server refuses this. Merging here first would lose the battle's upgrade tracker on this client.
        if (PracticeBattles.IsPracticeBattle(PlayerEncounter.EncounteredMobileParty.Army.LeaderParty?.MapEvent))
        {
            PlayerEncounter.Finish(true);
            return false;
        }

        using (new AllowedThread())
        {
            ArmyPatches.AddMobilePartyInArmy(MobileParty.MainParty, PlayerEncounter.EncounteredMobileParty.Army);
            MobileParty.MainParty.Army.AddPartyToMergedParties(MobileParty.MainParty);
        }
        var message = new MobilePartyInArmyAdded(PlayerEncounter.EncounteredMobileParty.Army, MobileParty.MainParty, true);
        MessageBroker.Instance.Publish(__instance, message);
        PlayerEncounter.Finish(true);
        return false;
    }
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixgame_menu_encounter_abandon_on_consequence()
    {
        var mainParty = MobileParty.MainParty;
        ((PlayerEncounter.Battle != null) ? PlayerEncounter.Battle : PlayerEncounter.EncounteredBattle).BeginWait();
        mainParty.SetMoveModeHold();
        mainParty.Army = null;
        PlayerEncounter.Finish(true);
        if (mainParty.BesiegerCamp != null)
        {
            MessageBroker.Instance.Publish(
                null,
                new BreakSiegeAttempted(mainParty, finishLocalMenus: false));
        }
        return false;
    }
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.leave_army_after_attack_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixleave_army_after_attack_on_consequence()
    {
        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.Finish(true);
        }
        else
        {
            GameMenu.ExitToLast();
        }
        if (Settlement.CurrentSettlement != null)
        {
            MessageBroker.Instance.Publish(MobileParty.MainParty, new EndSettlementEncounterAttempted(MobileParty.MainParty));
            PartyBase.MainParty.SetVisualAsDirty();
        }
        MobileParty.MainParty.Army = null;
        return false;
    }
}
