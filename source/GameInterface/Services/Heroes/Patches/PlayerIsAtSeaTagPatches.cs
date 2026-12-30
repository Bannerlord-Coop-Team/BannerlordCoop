using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation.Tags;

namespace GameInterface.Services.Heroes.Patches;

/// <summary>
/// Keeps the War Sails at-sea conversation tag from throwing on a prisoner held by no party.
/// </summary>
[HarmonyPatch(typeof(PlayerIsAtSeaTag))]
internal class PlayerIsAtSeaTagPatches
{
    [HarmonyPatch(nameof(PlayerIsAtSeaTag.IsApplicableTo))]
    [HarmonyPrefix]
    private static bool IsApplicableToPrefix(CharacterObject character, ref bool __result)
    {
        // Skip vanilla exactly where it dereferences null: the main hero's own mobile party, and the other hero's captor
        // party (vanilla allows a captor with no mobile party). A prisoner can be held by no party (battle loot, or until
        // the daily stuck-hero repair).
        var mainHero = Hero.MainHero;
        var hero = character?.HeroObject;
        var mainPartyMissing = mainHero.IsPrisoner
            ? mainHero.PartyBelongedToAsPrisoner?.MobileParty == null
            : mainHero.PartyBelongedTo == null;
        var heroCaptorMissing = hero == null || (hero.IsPrisoner && hero.PartyBelongedToAsPrisoner == null);
        if (!mainPartyMissing && !heroCaptorMissing) return true;

        __result = false;
        return false;
    }
}
