using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Patches;

/// <summary>Only the owner's encounter closes locally. The server applies the chosen ending.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LandlordNeedsAccessToVillageCommonsBranchPatches
{
    // Other players' parties can contain the same villager troops and come from the same village.
    [HarmonyPatch(typeof(Quest), nameof(Quest.HerdersTalkOnCondition))]
    [HarmonyPrefix]
    private static bool Herders(Quest __instance) => MobileParty.ConversationParty == __instance._herdersMobileParty;

    [HarmonyPatch(typeof(Quest), nameof(Quest.RivalPartyTalkOnCondition))]
    [HarmonyPrefix]
    private static bool Rival(Quest __instance) => MobileParty.ConversationParty == __instance._rivalMobileParty;

    [HarmonyPatch(typeof(Quest), nameof(Quest.SuccessWithVillagersSurrender))]
    [HarmonyPrefix]
    private static bool Surrender(Quest __instance) =>
        BeforeBranch(__instance, LandlordNeedsAccessToVillageCommonsBranch.VillagersSurrender);

    [HarmonyPatch(typeof(Quest), nameof(Quest.FailWithAcceptingCounterOffer))]
    [HarmonyPrefix]
    private static bool CounterOffer(Quest __instance) =>
        BeforeBranch(__instance, LandlordNeedsAccessToVillageCommonsBranch.AcceptCounterOffer);

    private static bool BeforeBranch(Quest quest, LandlordNeedsAccessToVillageCommonsBranch branch)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(quest, (byte)branch)) return true;

        if (PlayerEncounter.Current != null) PlayerEncounter.LeaveEncounter = true;
        return false;
    }
}
