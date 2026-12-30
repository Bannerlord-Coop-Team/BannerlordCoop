using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace GameInterface.Services.Armies.Patches;

/// <summary>
/// Routes the player's army join and leave
/// choices from encounter menus and lord
/// conversations to the server.
/// </summary>
[HarmonyPatch]
internal class ArmyDialogPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyDialogPatches>();

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_army_join_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefix(EncounterGameMenuBehavior __instance, MenuCallbackArgs args)
    {
        var message = new MobilePartyInArmyAdded(PlayerEncounter.EncounteredMobileParty.Army, MobileParty.MainParty, addPartyToMergedPartiesBool: true);
        MessageBroker.Instance.Publish(__instance, message);
        PlayerEncounter.Finish(true);
        return false;
    }

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.lord_considers_army_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixlord_considers_army_on_consequence(LordConversationsCampaignBehavior __instance)
    {
        var army = Hero.OneToOneConversationHero.PartyBelongedTo?.Army;
        if (army == null)
        {
            InformationManager.DisplayMessage(new InformationMessage(
                $"Failed to join {Hero.OneToOneConversationHero.Name}'s army"));
            return false;
        }
        var message = new MobilePartyInArmyAdded(army, MobileParty.MainParty, addPartyToMergedPartiesBool: true);
        MessageBroker.Instance.Publish(__instance, message);

        if (!PlayerEncounter.InsideSettlement) return false;

        // army_wait_at_settlement reads MainParty.Army on init, which only the server's echo sets
        if (!GameThread.WaitWhilePumping(() => MobileParty.MainParty.Army == army, DateTime.UtcNow.AddSeconds(5)))
        {
            InformationManager.DisplayMessage(new InformationMessage($"Failed to join {army.LeaderParty.Name}'s army"));
            Logger.Error("Player could not join army {Army}", army.Name);
            return false;
        }
        GameMenu.SwitchToMenu("army_wait_at_settlement");
        return false;
    }

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_lord_tell_gathering_player_joined_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixconversation_lord_tell_gathering_player_joined_on_consequence(LordConversationsCampaignBehavior __instance)
    {
        var army = Hero.OneToOneConversationHero.PartyBelongedTo.Army;
        var message = new MobilePartyInArmyAdded(army, MobileParty.MainParty, addPartyToMergedPartiesBool: false);
        MessageBroker.Instance.Publish(__instance, message);
        return false;
    }

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.lord_considers_joining_player_army_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixlord_considers_joining_player_army_on_consequence(LordConversationsCampaignBehavior __instance)
    {
        var party = Hero.OneToOneConversationHero.PartyBelongedTo;
        var message = new MobilePartyInArmyAdded(MobileParty.MainParty.Army, party, addPartyToMergedPartiesBool: true);
        MessageBroker.Instance.Publish(__instance, message);
        return false;
    }

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixgame_menu_encounter_abandon_on_consequence(EncounterGameMenuBehavior __instance)
    {
        if (!ContainerProvider.TryResolve<IArmyLeaver>(out var armyLeaver)) return true;
        var mainParty = MobileParty.MainParty;

        ((PlayerEncounter.Battle != null) ? PlayerEncounter.Battle : PlayerEncounter.EncounteredBattle).BeginWait();
        mainParty.SetMoveModeHold();

        MobileParty.MainParty.Army = null;
        armyLeaver.Leave(mainParty);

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
    private static bool Prefixleave_army_after_attack_on_consequence(EncounterGameMenuBehavior __instance)
    {
        if (!ContainerProvider.TryResolve<IArmyLeaver>(out var armyLeaver)) return true;
        var mainParty = MobileParty.MainParty;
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
            MessageBroker.Instance.Publish(mainParty, new EndSettlementEncounterAttempted(mainParty));
            PartyBase.MainParty.SetVisualAsDirty();
        }

        armyLeaver.Leave(mainParty);

        return false;
    }

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.player_ask_to_join_players_army_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixplayer_ask_to_join_players_army_on_consequence()
    {
        MessageBroker.Instance.Publish(null, new ChangeClanInfluence(Clan.PlayerClan,
            Campaign.Current.Models.ArmyManagementCalculationModel.
            CalculatePartyInfluenceCost(MobileParty.MainParty,
            Hero.OneToOneConversationHero.PartyBelongedTo)));
        return false;
    }
}
