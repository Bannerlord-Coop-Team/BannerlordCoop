using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RuralNotableInnAndOut.Patches;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// Patches the quest's endings after AutoSync has patched the setters they write, like the town's loyalty.
/// Patched earlier, an ending can keep an inlined copy of a setter that never reaches the clients.
/// </summary>
internal sealed class RuralNotableInnAndOutSync : IAutoSync
{
    public RuralNotableInnAndOutSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag questFeatureFlag)
    {
        if (!questFeatureFlag.IsEnabled) return;

        RuralNotableInnAndOutEndingPatches.AddPatches(collector);
    }
}
