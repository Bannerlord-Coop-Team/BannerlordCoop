using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Helpers;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtOfTradeBranchPatches
{
    // The owner starts its quest and journal like vanilla, the server loans the goods
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPrefix]
    private static bool Commission(Quest __instance)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return true;

        __instance.StartQuest();
        __instance.AddTrackedObject(__instance.QuestGiver.CurrentSettlement);
        var loaned = new TextObject("{=jKHkGzUn}As agreed, {SELECTED_ITEM_COUNT} {?IS_PLURAL}{.%}{PLURAL(SELECTED_ITEM)}{.%} have been{?}{.%}{SELECTED_ITEM}{.%} has been{\\?} added to your inventory.");
        loaned.SetTextVariable("SELECTED_ITEM", __instance._selectedItemObject.Name);
        loaned.SetTextVariable("SELECTED_ITEM_COUNT", __instance._selectedItemObjectCount);
        loaned.SetTextVariable("IS_PLURAL", __instance._selectedItemObjectCount > 1 ? 1 : 0);
        MBInformationManager.AddQuickInformation(loaned);
        __instance.AddLog(__instance.QuestStartedLogText1);
        __instance.AddLog(__instance.QuestStartedLogText2);
        __instance.AddLog(__instance.QuestStartedLogText3);
        var sold = new TextObject("{=GaXEmoFy}Sold {.%}{SELECTED_ITEM}{.%} amount:");
        sold.SetTextVariable("SELECTED_ITEM", __instance._selectedItemObject.Name);
        var gathered = new TextObject("{=pwnqk0Nj}Gathered denars from {.%}{SELECTED_ITEM}{.%}");
        gathered.SetTextVariable("SELECTED_ITEM", __instance._selectedItemObject.Name);
        __instance._soldItemAmountLog = __instance.AddDiscreteLog(TextObject.GetEmpty(), sold, __instance._soldCount, __instance._selectedItemObjectCount);
        __instance._gatheredDenarsLog = __instance.AddDiscreteLog(TextObject.GetEmpty(), gathered, __instance._gatheredDenars, __instance._targetDenarsToAchieve);
        dispatcher.BeforeQuestBranch(__instance, (byte)ArtOfTradeBranch.SellOnCommission);
        return false;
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

        // Sales run only on the owner's client, the server needs its totals to settle the choice
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed() && quest._soldItemAmountLog != null)
            MessageBroker.Instance.Publish(quest, new ArtOfTradeProgressChanged(quest));

        if (dispatcher.BeforeQuestBranch(quest, (byte)branch)) return true;

        MapEventHelper.OnConversationEnd();
        return false;
    }

    // The server's quest is never started, its listeners run through the owner relays
    [HarmonyPatch(typeof(Quest), nameof(Quest.RegisterEvents))]
    [HarmonyPrefix]
    private static bool RegisterEvents() => ModInformation.IsClient;

    // Bought goods start the quest before the server ends it, sales count only after a commission
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPrefix]
    private static bool Sale(Quest __instance) => __instance._soldItemAmountLog != null;

    // This patched listener can inline the progress setter QuestJournalProgressPatch watches, so the sale mirrors its journal itself
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPostfix]
    private static void SaleJournal(Quest __instance) => MessageBroker.Instance.Publish(__instance, new QuestJournalChanged(__instance));

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool Timeout() => ModInformation.IsServer;
}
