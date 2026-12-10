using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.UI;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Sends the owner through vanilla's betting fraud join menu and thug before the co-op tournament join.
/// </summary>
internal class BettingFraudArenaJoinRedirect : IArenaJoinRedirect
{
    private readonly IQuestFeatureFlag questFeatureFlag;

    public BettingFraudArenaJoinRedirect(IQuestFeatureFlag questFeatureFlag)
    {
        this.questFeatureFlag = questFeatureFlag;
    }

    public bool TryGetRedirectMenu(TournamentSessionSnapshot townSession, out string menuId)
    {
        menuId = null;
        var hasOngoingQuest = Campaign.Current.QuestManager.Quests.OfType<Quest>().Any(quest => quest.IsOngoing);
        // Quests are off in builds without TESTER, where the vanilla menu's quest patches are not applied
        if (!questFeatureFlag.IsEnabled || !CanFixTournament(townSession) || !hasOngoingQuest)
        {
            return false;
        }

        menuId = BettingFraudIssueBehavior.JoinTournamentForBettingFraudQuestMenuId;
        return true;
    }

    // A tournament already past preparation can only be watched, so there is nothing to fix
    internal static bool CanFixTournament(TournamentSessionSnapshot townSession)
    {
        return townSession == null || townSession.IsCompleted || townSession.Phase == TournamentSessionPhase.Preparation;
    }
}
