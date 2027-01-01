using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.ArtOfTrade.Patches;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

internal sealed class ArtOfTradeSync : IAutoSync
{
    public ArtOfTradeSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag questFeatureFlag)
    {
        if (!questFeatureFlag.IsEnabled) return;

        ArtOfTradeSalePatch.AddPatches(collector);
    }
}
