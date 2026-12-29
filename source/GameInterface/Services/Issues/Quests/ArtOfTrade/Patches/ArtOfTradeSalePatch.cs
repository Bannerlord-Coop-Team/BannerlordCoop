using Common;
using GameInterface.AutoSync;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

internal class ArtOfTradeSalePatch
{
    internal static void AddPatches(IAutoSyncPatchCollector collector)
    {
        // Compile the listener after QuestJournalProgressPatch so it can't inline the unpatched setter.
        collector.AddPrefix(AccessTools.Method(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange)),
            AccessTools.Method(typeof(ArtOfTradeSalePatch), nameof(CommissionOnlyPrefix)));
    }

    // Buying also starts the quest before the server ends it, but it has no commission journal.
    private static bool CommissionOnlyPrefix(Quest __instance) =>
        !ContainerProvider.TryResolve<IArtOfTradeLoanTracker>(out var loans) || loans.IsCommissioned(__instance);
}
