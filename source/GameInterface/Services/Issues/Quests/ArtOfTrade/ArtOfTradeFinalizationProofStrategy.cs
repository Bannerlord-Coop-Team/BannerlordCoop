using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

/// <summary>
/// Runs the owner's choice on the server. Sales only happen on the owner's client, so the totals a choice settles with
/// are read from the owner's journal the framework mirrors here. Loaning and counting lost goods read the owner's party.
/// </summary>
internal class ArtOfTradeFinalizationProofStrategy : IFinalizationProofStrategy, IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<ArtOfTradeFinalizationProofStrategy>();

    private readonly IArtOfTradeLoanTracker loans;
    private readonly ITextObjectComparer texts;

    public ArtOfTradeFinalizationProofStrategy(IArtOfTradeLoanTracker loans, ITextObjectComparer texts)
    {
        this.loans = loans;
        this.texts = texts;
    }

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest trade)) return false;

        var branch = (ArtOfTradeBranch)proof;
        if (branch < ArtOfTradeBranch.SellOnCommission || branch > ArtOfTradeBranch.BreakAgreement) return false;

        // Buying and the commission answer the open offer, the other choices settle a commission
        var expectsCommission = branch != ArtOfTradeBranch.SellOnCommission && branch != ArtOfTradeBranch.BuyGoods;
        if (!trade.IsOngoing || loans.IsCommissioned(trade) != expectsCommission)
        {
            Logger.Warning("Skipping {branch} for {quest}: ongoing {ongoing}, commissioned {commissioned}",
                branch, trade.StringId, trade.IsOngoing, loans.IsCommissioned(trade));
            return true;
        }

        switch (branch)
        {
            case ArtOfTradeBranch.SellOnCommission:
                Commission(trade);
                break;
            case ArtOfTradeBranch.BuyGoods:
                Buy(trade);
                break;
            case ArtOfTradeBranch.PaySaleProceeds:
                TryRun(trade, branch, () => !trade._productsUndersold, trade.QuestSuccessPlayerSoldTheProducts);
                break;
            case ArtOfTradeBranch.PayAgreedSum:
                TryRun(trade, branch, () => CanSettleUndersold(trade) && trade.PlayerPayAgreedDenarsClickableCondition(out _),
                    trade.PlayerPaidAgreedDenarsQuestSuccess);
                break;
            case ArtOfTradeBranch.BreakAgreement:
                TryRun(trade, branch, () => CanSettleUndersold(trade) && trade.PlayerFailWithGoldClickableCondition(out _),
                    trade.QuestFailedPlayerBrokeTheAgreement);
                break;
        }

        return true;
    }

    private void Commission(Quest trade)
    {
        // The server never runs QuestAcceptedConsequences, binding the owner's sold log is what marks its quest commissioned
        if (!TryBindMirroredJournal(trade))
        {
            Logger.Warning("Skipping the commission of {quest}: the owner's commission journal was not mirrored", trade.StringId);
            return;
        }

        MobileParty.MainParty.ItemRoster.AddToCounts(trade._selectedItemObject, trade._selectedItemObjectCount);
    }

    private static void Buy(Quest trade)
    {
        if (trade.PlayerBuyClickableOptionCondition(out _))
        {
            trade.QuestFinishedPlayerBoughtTheGoods();
            return;
        }

        // The owner's gold changed after the dialog, the open offer can't be restored without its dialog
        trade.CompleteQuestWithCancel(new TextObject(
            "{=str_coop_art_of_trade_purchase_refused}You no longer had the gold to buy the goods, so the deal was called off."));
    }

    private void TryRun(Quest trade, ArtOfTradeBranch branch, Func<bool> canSettle, Action settle)
    {
        if (!TryBindMirroredJournal(trade))
        {
            Logger.Warning("Skipping {branch} for {quest}: the owner's sale journal was not mirrored", branch, trade.StringId);
            return;
        }

        if (!canSettle())
        {
            Logger.Warning("Skipping {branch} for {quest}: sold {sold} of {goods}, gathered {gathered} of {target}, days {days}",
                branch, trade.StringId, trade._soldCount, trade._selectedItemObjectCount, trade._gatheredDenars,
                trade._targetDenarsToAchieve, trade._daysPassed);
            return;
        }

        settle();
    }

    // Binds the progress rows the owner wrote and the framework mirrored here, and reads the sale totals from them
    private bool TryBindMirroredJournal(Quest trade)
    {
        // QuestAcceptedConsequences adds the sold log before the gathered log, so First and Last tell them apart when both ranges match
        var sold = trade.JournalEntries.FirstOrDefault(log => log.Range == trade._selectedItemObjectCount);
        var gathered = trade.JournalEntries.LastOrDefault(log => log.Range == trade._targetDenarsToAchieve);
        if (sold == null || gathered == null) return false;

        trade._soldItemAmountLog = sold;
        trade._gatheredDenarsLog = gathered;
        trade._soldCount = sold.CurrentProgress;
        trade._gatheredDenars = gathered.CurrentProgress;
        trade._productsUndersold = trade._gatheredDenars < trade._targetDenarsToAchieve;

        // Vanilla's HourlyTick adds the under-sold log in the same step that counts the one day it checks
        var underSold = trade.QuestReadyToBeFinishedUnderSoldLogText;
        trade._underSoldLogAdded = trade.JournalEntries.Any(log => texts.SameKey(log.LogText, underSold));
        trade._daysPassed = trade._underSoldLogAdded ? 1 : 0;
        return true;
    }

    // Vanilla's under-sold option condition, QuestCanBeFinalized && _productsUndersold, minus the conversation check
    private static bool CanSettleUndersold(Quest trade) =>
        trade._productsUndersold &&
        (trade.ItemCountLeftToSell <= 0 || (trade._daysPassed >= 1 && trade.CheckIfPlayerLostItem()));
}
