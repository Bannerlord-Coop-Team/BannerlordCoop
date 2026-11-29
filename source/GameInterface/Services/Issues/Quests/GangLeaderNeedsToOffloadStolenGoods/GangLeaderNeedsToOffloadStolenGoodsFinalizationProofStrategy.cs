using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

internal class GangLeaderNeedsToOffloadStolenGoodsFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderNeedsToOffloadStolenGoodsFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest gangLeaderQuest))
        {
            return false;
        }

        var branch = (GangLeaderNeedsToOffloadStolenGoodsBranch)proof;

        switch (branch)
        {
            case GangLeaderNeedsToOffloadStolenGoodsBranch.SuccessByKeepingGoods:
                if (CanHandIn(gangLeaderQuest, branch, paid: true)) gangLeaderQuest.SucceedQuestByPayingAndKeepingTheGoods();
                return true;
            case GangLeaderNeedsToOffloadStolenGoodsBranch.SuccessByGivingGoodsBack:
                if (CanHandIn(gangLeaderQuest, branch, paid: true)) gangLeaderQuest.SucceedQuestByPayingAndGivingTheGoodsBack();
                return true;
            case GangLeaderNeedsToOffloadStolenGoodsBranch.BetrayalByKeepingGoods:
                if (CanHandIn(gangLeaderQuest, branch, paid: false)) gangLeaderQuest.FailQuestByKeepingTheGoods();
                return true;
            case GangLeaderNeedsToOffloadStolenGoodsBranch.BetrayalByGivingGoodsBack:
                if (CanHandIn(gangLeaderQuest, branch, paid: false)) gangLeaderQuest.FailQuestByGivingBackTheGoods();
                return true;
            default:
                return false;
        }
    }

    // Vanilla's merchant only meets an owner carrying the goods, and picks the branch by whether they paid for them
    private static bool CanHandIn(Quest quest, GangLeaderNeedsToOffloadStolenGoodsBranch branch, bool paid)
    {
        if (quest._playerHasTheGoods && quest._isPayingForGoods == paid) return true;

        Logger.Warning("Skipped {branch} for {quest}, the server's quest has the goods {hasGoods} and paid {paid}",
            branch, quest.StringId, quest._playerHasTheGoods, quest._isPayingForGoods);
        return false;
    }
}
