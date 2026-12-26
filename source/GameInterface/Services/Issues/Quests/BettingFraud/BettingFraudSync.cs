using GameInterface.AutoSync;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// The four branch methods set <see cref="Town.Security"/> and are registered as target methods, so the change is caught
/// even when the setter is inlined.
/// </summary>
internal class BettingFraudSync : IAutoSync
{
    public BettingFraudSync(AutoSyncRegistry registry)
    {
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(Quest), nameof(Quest.MainHeroSuccessfullyFixedTournaments)));
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(Quest), nameof(Quest.MainHeroFailToFixTournaments)));
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(Quest), nameof(Quest.MainHeroChooseNotToFixTournaments)));
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(Quest), nameof(Quest.MainHeroAcceptsCounterOffer)));
    }
}
