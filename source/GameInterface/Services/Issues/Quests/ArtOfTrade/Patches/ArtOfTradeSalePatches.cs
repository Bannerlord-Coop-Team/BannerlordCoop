using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

/// <summary>Restricts sales to commissions and defers lost goods checks until the server's loan arrives.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ArtOfTradeSalePatches
{
    // Bought goods start the quest before the server ends it, sales count only after a commission
    internal static bool Sale(Quest __instance) =>
        !ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans) || loans.IsCommissioned(__instance);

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

    // The server's loan reaches the owner's party through this overload, so an arrived loan stops holding back LostGoods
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
