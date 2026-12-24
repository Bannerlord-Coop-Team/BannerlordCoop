using HarmonyLib;
using TaleWorlds.CampaignSystem;
using GameInterface.Services.Heroes.Extensions;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using GameInterface.Services.Workshops;

namespace GameInterface.Services.Clans.Patches;

[HarmonyPatch]
internal class CoopClanDialoguePatches
{
    [HarmonyPatch(typeof(CompanionRolesCampaignBehavior), nameof(CompanionRolesCampaignBehavior.companion_fire_condition))]
    [HarmonyPostfix]
    public static void CompanionFireConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(CompanionRolesCampaignBehavior), nameof(CompanionRolesCampaignBehavior.lead_a_party_clickable_condition))]
    [HarmonyPostfix]
    public static void LeadAPartyClickableConditionPostfix(ref bool __result, ref TextObject reason)
        => CheckCanManageClan(ref __result, ref reason, "str_coop_clan_party_leader_only");

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_clan_member_manage_inventory_on_condition))]
    [HarmonyPostfix]
    public static void ConversationClanMemberManageInventoryOnConditionPostfix(ref bool __result)
        => CheckCanManageParty(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_clan_member_manage_troops_on_condition))]
    [HarmonyPostfix]
    public static void ConversationClanMemberManageTroopsOnConditionPostfix(ref bool __result)
        => CheckCanManageParty(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_hero_hire_on_condition))]
    [HarmonyPostfix]
    public static void ConversationHeroHireOnConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(CaravanConversationsCampaignBehavior), nameof(CaravanConversationsCampaignBehavior.conversation_caravan_build_clickable_condition))]
    [HarmonyPostfix]
    public static void ConversationCaravanBuildClickableConditionPostfix(ref bool __result, ref TextObject explanation)
        => CheckCanManageClan(ref __result, ref explanation, "str_coop_clan_caravans_leader_only");

    [HarmonyPatch(typeof(WorkshopsCharactersCampaignBehavior), nameof(WorkshopsCharactersCampaignBehavior.can_player_buy_workshop_clickable_condition))]
    [HarmonyPostfix]
    public static void CanPlayerBuyWorkshopClickableConditionPostfix(Workshop workshop, ref bool __result, ref TextObject explanation)
    {
        if (CoopClanPermissions.CanManageClan(Hero.MainHero.Clan)) return;
        if (!ContainerProvider.TryResolve<IWorkshopManagement>(out var management) || !management.CanBuy(Hero.MainHero))
        {
            __result = false;
            explanation = GameTexts.FindText("str_coop_workshop_steward_purchase_denied");
            return;
        }

        if (!__result) return;

        int limit = Campaign.Current.Models.WorkshopModel.GetMaxWorkshopCountForClanTier(Hero.MainHero.Clan.Tier);
        if (Hero.MainHero.Clan.Leader.OwnedWorkshops.Count >= limit)
        {
            __result = false;
            explanation = new TextObject("{=Mzs39I2G}You have reached the maximum amount of workshops you can have.");
        }
    }

    [HarmonyPatch(typeof(NotableSupportersCampaignBehavior), nameof(NotableSupportersCampaignBehavior.notable_support_request_on_condition))]
    [HarmonyPostfix]
    public static void NotableSupportRequestOnConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(NotableSupportersCampaignBehavior), nameof(NotableSupportersCampaignBehavior.notable_support_end_on_condition))]
    [HarmonyPostfix]
    public static void NotableSupportEndOnConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_player_want_to_join_faction_as_mercenary_or_vassal_on_condition))]
    [HarmonyPostfix]
    public static void JoinKingdomConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_player_is_offering_vassalage_while_at_mercenary_service_on_condition))]
    [HarmonyPostfix]
    public static void BecomeVassalConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_player_is_leaving_faction_on_condition))]
    [HarmonyPostfix]
    public static void LeaveKingdomConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_player_want_to_end_service_as_mercenary_on_condition))]
    [HarmonyPostfix]
    public static void EndMercenaryServiceConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(LordConversationsCampaignBehavior), nameof(LordConversationsCampaignBehavior.conversation_lord_request_mission_ask_on_condition))]
    [HarmonyPostfix]
    public static void MercenaryOfferConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(GovernorCampaignBehavior), nameof(GovernorCampaignBehavior.governor_talk_kingdom_creation_start_on_condition))]
    [HarmonyPostfix]
    public static void CreateKingdomConditionPostfix(ref bool __result)
        => CheckCanManageClan(ref __result);

    [HarmonyPatch(typeof(RomanceCampaignBehavior), nameof(RomanceCampaignBehavior.FindPlayerRelativesEligibleForMarriage))]
    [HarmonyPostfix]
    public static void FindPlayerRelativesEligibleForMarriagePostfix(List<CharacterObject> __result)
    {
        if (!CoopClanPermissions.CanManageClan(Hero.MainHero.Clan))
            __result.Clear();
        else
            __result.RemoveAll(character => character.HeroObject.IsPlayerHero());
    }

    [HarmonyPatch(typeof(RomanceCampaignBehavior), nameof(RomanceCampaignBehavior.MarriageCourtshipPossibility))]
    [HarmonyPostfix]
    public static void MarriageCourtshipPossibilityPostfix(Hero person1, Hero person2, ref bool __result)
    {
        __result = __result && !person2.IsPlayerHero() &&
            (person1 == Hero.MainHero ||
                (!person1.IsPlayerHero() && CoopClanPermissions.CanManageClan(person1.Clan)));
    }

    private static void CheckCanManageClan(ref bool __result)
    {
        if (!CoopClanPermissions.CanManageClan(Hero.MainHero.Clan))
        {
            __result = false;
        }
    }

    // Keeps the option visible but disabled with a reason, otherwise members see it missing or greyed out with no hint
    private static void CheckCanManageClan(ref bool __result, ref TextObject explanation, string reasonId)
    {
        if (CoopClanPermissions.CanManageClan(Hero.MainHero.Clan)) return;

        __result = false;
        explanation = GameTexts.FindText(reasonId);
    }

    private static void CheckCanManageParty(ref bool __result)
    {
        if (!CoopClanPermissions.CanManageParty(Hero.OneToOneConversationHero?.PartyBelongedTo))
        {
            __result = false;
        }
    }
}
