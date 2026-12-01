using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

internal sealed class ArtOfTradeSync : IAutoSync
{
    public ArtOfTradeSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag questFeatureFlag)
    {
        if (!questFeatureFlag.IsEnabled) return;

        // Compile the sale listener after QuestJournalProgressPatch so it can't inline the unpatched setter.
        collector.AddPrefix(AccessTools.Method(typeof(Quest), nameof(Quest.OnPlayerInventoryExchange)),
            AccessTools.Method(typeof(ArtOfTradeSalePatches), nameof(ArtOfTradeSalePatches.Sale)));
    }
}
