using GameInterface.AutoSync;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>Syncs the town security the ending branches change, the patched branches can inline the setter.</summary>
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
