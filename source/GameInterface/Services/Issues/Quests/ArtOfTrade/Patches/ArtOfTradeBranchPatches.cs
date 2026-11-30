using Common;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Utils;
using HarmonyLib;
using Helpers;
using System.Collections.Generic;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtOfTradeBranchPatches
{
    // The owner starts its quest and journal like vanilla, the server loans the goods through the commission branch
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CommissionGoods(IEnumerable<CodeInstruction> instructions) =>
        ItemGrantSkipTranspiler.SkipSingleItemGrant(instructions, "The Art of the Trade commission");

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPostfix]
    private static void Commission(Quest __instance)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed()) return;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return;

        if (ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans)) loans.Await(__instance);
        dispatcher.BeforeQuestBranch(__instance, (byte)ArtOfTradeBranch.SellOnCommission);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestFinishedPlayerBoughtTheGoods))]
    [HarmonyPrefix]
    private static bool Buy(Quest __instance) => BeforeBranch(__instance, ArtOfTradeBranch.BuyGoods);

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestSuccessPlayerSoldTheProducts))]
    [HarmonyPrefix]
    private static bool Proceeds(Quest __instance) => BeforeBranch(__instance, ArtOfTradeBranch.PaySaleProceeds);

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerPaidAgreedDenarsQuestSuccess))]
    [HarmonyPrefix]
    private static bool Pay(Quest __instance) => BeforeBranch(__instance, ArtOfTradeBranch.PayAgreedSum);

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestFailedPlayerBrokeTheAgreement))]
    [HarmonyPrefix]
    private static bool Break(Quest __instance) => BeforeBranch(__instance, ArtOfTradeBranch.BreakAgreement);

    private static bool BeforeBranch(Quest quest, ArtOfTradeBranch branch)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return true;
        if (dispatcher.BeforeQuestBranch(quest, (byte)branch)) return true;

        MapEventHelper.OnConversationEnd();
        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool Timeout() => ModInformation.IsServer;
}
