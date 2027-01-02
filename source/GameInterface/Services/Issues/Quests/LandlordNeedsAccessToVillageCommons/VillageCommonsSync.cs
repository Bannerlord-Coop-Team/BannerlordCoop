using Common;
using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Installs the tick guard after AutoSync so HourlyTick cannot inline the original IsInvulnerable setter.</summary>
internal sealed class VillageCommonsSync : IAutoSync
{
    public VillageCommonsSync(IAutoSyncPatchCollector collector, IQuestFeatureFlag feature)
    {
        if (!feature.IsEnabled) return;
        collector.AddPrefix(AccessTools.Method(typeof(Quest), nameof(Quest.HourlyTick)),
            AccessTools.Method(typeof(VillageCommonsSync), nameof(ServerOnly)));
    }

    private static bool ServerOnly() => ModInformation.IsServer;
}
