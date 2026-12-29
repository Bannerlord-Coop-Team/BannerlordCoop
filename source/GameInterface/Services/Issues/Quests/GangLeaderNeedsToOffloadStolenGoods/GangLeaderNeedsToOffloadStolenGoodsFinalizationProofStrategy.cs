using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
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
                return TryHandIn(gangLeaderQuest, branch, paid: true, gangLeaderQuest.SucceedQuestByPayingAndKeepingTheGoods);
            case GangLeaderNeedsToOffloadStolenGoodsBranch.SuccessByGivingGoodsBack:
                return TryHandIn(gangLeaderQuest, branch, paid: true, gangLeaderQuest.SucceedQuestByPayingAndGivingTheGoodsBack);
            case GangLeaderNeedsToOffloadStolenGoodsBranch.BetrayalByKeepingGoods:
                return TryHandIn(gangLeaderQuest, branch, paid: false, gangLeaderQuest.FailQuestByKeepingTheGoods);
            case GangLeaderNeedsToOffloadStolenGoodsBranch.BetrayalByGivingGoodsBack:
                return TryHandIn(gangLeaderQuest, branch, paid: false, gangLeaderQuest.FailQuestByGivingBackTheGoods);
            default:
                return false;
        }
    }

    // Vanilla's merchant only meets an owner carrying the goods, and picks the branch by whether they paid for them
    private static bool TryHandIn(Quest quest, GangLeaderNeedsToOffloadStolenGoodsBranch branch, bool paid, Action handIn)
    {
        if (quest._playerHasTheGoods && quest._isPayingForGoods == paid)
            handIn();
        else
            Logger.Warning("Skipped {branch} for {quest}, the server's quest has the goods {hasGoods} and paid {paid}",
                branch, quest.StringId, quest._playerHasTheGoods, quest._isPayingForGoods);

        return true;
    }
}
