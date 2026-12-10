using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// Runs the ending the owner's thug dialog asked for, only when the server's judged tournaments lead to it.
/// </summary>
internal class BettingFraudFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase questBase, byte proof)
    {
        if (!(questBase is Quest quest))
        {
            return false;
        }

        var branch = (BettingFraudBranch)proof;
        if (!Enum.IsDefined(typeof(BettingFraudBranch), branch))
        {
            return false;
        }

        var state = quest._afterTournamentConversationState;
        if (!IsBranchAllowed(branch, state, quest._counterOfferAccepted, quest._counterOfferNotable != null))
        {
            Logger.Warning("Skipping betting fraud branch {branch} for {quest}: the server's state is {state}, counter offer accepted {accepted}",
                branch, quest.StringId, state, quest._counterOfferAccepted);
            return true;
        }

        switch (branch)
        {
            case BettingFraudBranch.Success:
                quest.MainHeroSuccessfullyFixedTournaments();
                break;
            case BettingFraudBranch.Fail:
                quest.MainHeroFailToFixTournaments();
                break;
            case BettingFraudBranch.NotFixed:
                quest.MainHeroChooseNotToFixTournaments();
                break;
            case BettingFraudBranch.CounterOffer:
                quest.MainHeroAcceptsCounterOffer();
                break;
        }

        return true;
    }

    // Whether the server's judged state leads to the ending the owner's thug dialog asked for
    internal static bool IsBranchAllowed(BettingFraudBranch branch, ConversationState state, bool counterOfferAccepted,
        bool hasCounterOfferNotable)
    {
        return branch switch
        {
            BettingFraudBranch.Success => state == ConversationState.BigReward,
            BettingFraudBranch.Fail => state == ConversationState.SecondMinorOffense,
            BettingFraudBranch.NotFixed => state == ConversationState.MajorOffense && !counterOfferAccepted,
            BettingFraudBranch.CounterOffer => state == ConversationState.MajorOffense && counterOfferAccepted && hasCounterOfferNotable,
            _ => false,
        };
    }
}
