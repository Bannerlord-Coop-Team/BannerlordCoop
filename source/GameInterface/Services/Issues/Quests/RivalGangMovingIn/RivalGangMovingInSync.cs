using Common;
using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Install world listener guards after AutoSync patches the power and security writes.</summary>
internal sealed class RivalGangMovingInSync : IAutoSync
{
    public RivalGangMovingInSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag feature)
    {
        if (!feature.IsEnabled) return;
        var prefix = AccessTools.Method(typeof(RivalGangMovingInSync), nameof(ServerOnly));
        foreach (var name in new[]
        {
            nameof(Quest.OnSettlementOwnerChanged), nameof(Quest.OnWarDeclared), nameof(Quest.OnClanChangedKingdom),
            nameof(Quest.OnHeroKilled), nameof(Quest.OnSiegeEventStarted), nameof(Quest.OnPlayerAlleyFightEnd)
        })
        {
            collector.AddPrefix(AccessTools.Method(typeof(Quest), name), prefix);
        }
    }

    private static bool ServerOnly() => ModInformation.IsServer;
}
