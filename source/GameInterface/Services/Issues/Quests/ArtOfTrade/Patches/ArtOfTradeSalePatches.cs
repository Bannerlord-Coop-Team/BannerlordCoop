using Common;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

/// <summary>The owner's sales, their journal mirror and the lost goods check, which wait for the server's loan.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtOfTradeSalePatches
{
    // Bought goods start the quest before the server ends it, sales count only after a commission
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPrefix]
    private static bool Sale(Quest __instance)
    {
        if (!ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans)) return true;
        return loans.IsCommissioned(__instance);
    }

    // This patched listener can inline the progress setter QuestJournalProgressPatch watches, so the sale mirrors its journal itself
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange))]
    [HarmonyPostfix]
    private static void SaleJournal(Quest __instance)
    {
        if (ModInformation.IsServer || QuestJournalReplay.IsActive) return;
        if (!ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans) || !loans.IsCommissioned(__instance)) return;

        MessageBroker.Instance.Publish(__instance, new QuestJournalChanged(__instance));
    }

    // Bought goods or a loan the server hasn't delivered yet would read as lost
    [HarmonyPatch(typeof(Quest), nameof(Quest.HourlyTick))]
    [HarmonyPrefix]
    private static bool LostGoods(Quest __instance)
    {
        if (!ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans)) return true;
        if (!loans.IsCommissioned(__instance)) return false;

        loans.RemoveArrived();
        return !loans.IsAwaiting(__instance);
    }

    [HarmonyPatch(typeof(ItemRoster), nameof(ItemRoster.AddToCounts), new[] { typeof(EquipmentElement), typeof(int) })]
    [HarmonyPostfix]
    private static void LoanArrived(ItemRoster __instance, int number)
    {
        if (ModInformation.IsServer || number <= 0) return;
        if (__instance != MobileParty.MainParty?.ItemRoster) return;
        if (!ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans)) return;

        loans.RemoveArrived();
    }
}
