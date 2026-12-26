using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Patches;

/// <summary>Hands the endings the thug's dialog runs on the owner's client to the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class BettingFraudBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.MainHeroSuccessfullyFixedTournaments))]
    [HarmonyPrefix]
    private static bool SuccessPrefix(Quest __instance) => Before(__instance, BettingFraudBranch.Success);

    [HarmonyPatch(typeof(Quest), nameof(Quest.MainHeroFailToFixTournaments))]
    [HarmonyPrefix]
    private static bool FailPrefix(Quest __instance) => Before(__instance, BettingFraudBranch.Fail);

    [HarmonyPatch(typeof(Quest), nameof(Quest.MainHeroChooseNotToFixTournaments))]
    [HarmonyPrefix]
    private static bool NotFixedPrefix(Quest __instance) => Before(__instance, BettingFraudBranch.NotFixed);

    [HarmonyPatch(typeof(Quest), nameof(Quest.MainHeroAcceptsCounterOffer))]
    [HarmonyPrefix]
    private static bool CounterOfferPrefix(Quest __instance) => Before(__instance, BettingFraudBranch.CounterOffer);

    // The relation loss runs once, on the server as the owner
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimeoutPrefix() => ModInformation.IsServer;

    private static bool Before(Quest quest, BettingFraudBranch branch)
    {
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(quest, (byte)branch);
    }
}
