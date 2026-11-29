using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Helpers;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtOfTradeBranchPatches
{
    // The owner starts its quest and journal like vanilla, the server loans the goods through the commission branch
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CommissionGoods(IEnumerable<CodeInstruction> instructions)
    {
        var add = AccessTools.Method(typeof(ItemRoster), nameof(ItemRoster.AddToCounts), new[] { typeof(ItemObject), typeof(int) });
        var replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(add))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(ArtOfTradeBranchPatches), nameof(LoanGoods));
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1) throw new InvalidOperationException("The Art of the Trade commission item grant changed");
    }

    private static int LoanGoods(ItemRoster roster, ItemObject item, int count) => -1;

    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPostfix]
    private static void Commission(Quest __instance)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed() ||
            !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return;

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

        // Sales run only on the owner's client, the server needs its totals to settle the choice
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed() && quest._soldItemAmountLog != null)
            MessageBroker.Instance.Publish(quest, new ArtOfTradeChoiceMade(quest));

        if (dispatcher.BeforeQuestBranch(quest, (byte)branch)) return true;

        MapEventHelper.OnConversationEnd();
        return false;
    }

    // Bought goods start the quest before the server ends it, sales count only after a commission
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPrefix]
    private static bool Sale(Quest __instance) => __instance._soldItemAmountLog != null;

    // This patched listener can inline the progress setter QuestJournalProgressPatch watches, so the sale mirrors its journal itself
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPostfix]
    private static void SaleJournal(Quest __instance) => MessageBroker.Instance.Publish(__instance, new QuestJournalChanged(__instance));

    // Bought goods or a loan the server hasn't delivered yet would read as lost
    [HarmonyPatch(typeof(Quest), nameof(Quest.HourlyTick))]
    [HarmonyPrefix]
    private static bool LostGoods(Quest __instance) =>
        __instance._soldItemAmountLog != null &&
        !(ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans) && loans.IsAwaiting(__instance));

    [HarmonyPatch(typeof(ItemRoster), nameof(ItemRoster.AddToCounts), new[] { typeof(EquipmentElement), typeof(int) })]
    [HarmonyPostfix]
    private static void LoanArrived(ItemRoster __instance, int number)
    {
        if (ModInformation.IsClient && number > 0 && __instance == MobileParty.MainParty?.ItemRoster &&
            ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans)) loans.OnPartyGoodsAdded();
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool Timeout() => ModInformation.IsServer;
}
