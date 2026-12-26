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
        // Quests are off in builds without TESTER, where the vanilla menu's quest patches are not applied
        if (!questFeatureFlag.IsEnabled)
        {
            return false;
        }

        // A tournament the owner can only watch has nothing to fix
        if (!CoopTournamentCampaignBehavior.CanJoin(townSession))
        {
            return false;
        }

        var hasOngoingQuest = Campaign.Current.QuestManager.Quests.OfType<Quest>().Any(quest => quest.IsOngoing);
        if (!hasOngoingQuest)
        {
            return false;
        }

        menuId = BettingFraudIssueBehavior.JoinTournamentForBettingFraudQuestMenuId;
        return true;
    }
}
