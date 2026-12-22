using Common;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Utils;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.ArtisanCantSellProductsAtAFairPriceIssueBehavior.ArtisanCantSellProductsAtAFairPriceIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtisanProducts.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtisanProductsBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.DeliverItemsPartiallyOnConsequence))]
    [HarmonyPrefix]
    private static bool Partial(Quest __instance) => Before(__instance, ArtisanProductsBranch.PartialDelivery);

    [HarmonyPatch(typeof(Quest), nameof(Quest.DeliverItemsFullyOnConsequence))]
    [HarmonyPrefix]
    private static bool Full(Quest __instance) => Before(__instance, ArtisanProductsBranch.FullDelivery);

    [HarmonyPatch(typeof(Quest), nameof(Quest.DeliverItemsRejectOnConsequence))]
    [HarmonyPrefix]
    private static bool Reject(Quest __instance) => Before(__instance, ArtisanProductsBranch.RefuseDelivery);

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestFailedWithRefusal))]
    [HarmonyPrefix]
    private static bool Surrender(Quest __instance) => Before(__instance, ArtisanProductsBranch.SurrenderGoods);

    [HarmonyPatch(typeof(Quest), nameof(Quest.RefuseCounterOfferConsequences))]
    [HarmonyPrefix]
    private static bool Refuse(Quest __instance) => Before(__instance, ArtisanProductsBranch.RefuseMerchant);

    private static bool Before(Quest quest, ArtisanProductsBranch branch)
        => !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) || dispatcher.BeforeQuestBranch(quest, (byte)branch);

    // Acceptance grants the goods once on the server through the accept strategy.
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Accept(IEnumerable<CodeInstruction> instructions) =>
        ItemGrantSkipTranspiler.SkipSingleItemGrant(instructions, "The artisan quest accept");
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtisanProductsCompletionProgressPatch
{
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> Targets()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnFailed));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnCompleteWithSuccess));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    [HarmonyPrefix]
    private static bool Before() => ModInformation.IsServer;

}
