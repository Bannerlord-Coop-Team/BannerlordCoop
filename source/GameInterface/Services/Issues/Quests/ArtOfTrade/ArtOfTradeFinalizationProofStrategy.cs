using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

// Loaning the goods and counting lost goods read the owner's party
internal class ArtOfTradeFinalizationProofStrategy : IFinalizationProofStrategy, IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArtOfTradeFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest trade)) return false;

        var branch = (ArtOfTradeBranch)proof;
        if (branch < ArtOfTradeBranch.SellOnCommission || branch > ArtOfTradeBranch.BreakAgreement) return false;

        // Vanilla sets the sold log when the goods are loaned, so it tells a commission from an open offer
        var commissioned = trade._soldItemAmountLog != null;
        var answersOffer = branch == ArtOfTradeBranch.SellOnCommission || branch == ArtOfTradeBranch.BuyGoods;
        if (!trade.IsOngoing || commissioned == answersOffer)
        {
            Logger.Warning("Skipping {branch} for {quest}: ongoing {ongoing}, commissioned {commissioned}",
                branch, trade.StringId, trade.IsOngoing, commissioned);
            return true;
        }

        switch (branch)
        {
            case ArtOfTradeBranch.SellOnCommission:
                Commission(trade);
                break;
            case ArtOfTradeBranch.BuyGoods:
                if (trade.PlayerBuyClickableOptionCondition(out _)) trade.QuestFinishedPlayerBoughtTheGoods();
                // The owner's gold changed after the dialog, the open offer can't be restored without its dialog
                else trade.CompleteQuestWithCancel(new TextObject(
                    "{=str_coop_art_of_trade_purchase_refused}You no longer had the gold to buy the goods, so the deal was called off."));
                break;
            case ArtOfTradeBranch.PaySaleProceeds:
                if (!trade._productsUndersold) trade.QuestSuccessPlayerSoldTheProducts();
                else Logger.Warning("Skipping sale proceeds for {quest}: gathered {gathered} of {target}",
                    trade.StringId, trade._gatheredDenars, trade._targetDenarsToAchieve);
                break;
            case ArtOfTradeBranch.PayAgreedSum:
                if (CanSettleUndersold(trade) && trade.PlayerPayAgreedDenarsClickableCondition(out _)) trade.PlayerPaidAgreedDenarsQuestSuccess();
                else Logger.Warning("Skipping the agreed sum for {quest}: the owner can't settle or pay", trade.StringId);
                break;
            case ArtOfTradeBranch.BreakAgreement:
                if (CanSettleUndersold(trade) && trade.PlayerFailWithGoldClickableCondition(out _)) trade.QuestFailedPlayerBrokeTheAgreement();
                else Logger.Warning("Skipping the broken agreement for {quest}: the owner can't settle or pay", trade.StringId);
                break;
        }

        return true;
    }

    // The owner's client already wrote vanilla's commission journal, which the framework mirrored here
    private static void Commission(Quest trade)
    {
        trade._soldItemAmountLog = trade.JournalEntries.FirstOrDefault(log => log.Range == trade._selectedItemObjectCount);
        trade._gatheredDenarsLog = trade.JournalEntries.LastOrDefault(log => log.Range == trade._targetDenarsToAchieve);
        if (trade._soldItemAmountLog == null || trade._gatheredDenarsLog == null)
        {
            Logger.Warning("The commission journal of {quest} was not mirrored before its goods were loaned", trade.StringId);
            trade._soldItemAmountLog ??= new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), null, 0, trade._selectedItemObjectCount, LogType.Discreate);
            trade._gatheredDenarsLog ??= new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), null, 0, trade._targetDenarsToAchieve, LogType.Discreate);
        }

        MobileParty.MainParty.ItemRoster.AddToCounts(trade._selectedItemObject, trade._selectedItemObjectCount);
    }

    // Vanilla's QuestCanBeFinalized without its conversation check, the dedicated server has no conversation
    private static bool CanSettleUndersold(Quest trade) =>
        trade._productsUndersold &&
        (trade.ItemCountLeftToSell <= 0 || (trade._daysPassed >= 1 && trade.CheckIfPlayerLostItem()));
}
