using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Patches;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>Queues the stolen goods quest patches when quest support is enabled.</summary>
internal sealed class GangLeaderNeedsToOffloadStolenGoodsSync : IAutoSync
{
    public GangLeaderNeedsToOffloadStolenGoodsSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag questFeatureFlag)
    {
        if (!questFeatureFlag.IsEnabled) return;

        // Queue after AutoSync's setter patch so the compiled accept cannot inline the unpatched IsVisible setter.
        GangLeaderNeedsToOffloadStolenGoodsHideoutRevealPatch.AddPatches(collector);
    }
}
