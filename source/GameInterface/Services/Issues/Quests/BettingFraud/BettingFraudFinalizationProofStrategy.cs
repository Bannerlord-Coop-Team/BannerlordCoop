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
        var allowed = branch switch
        {
            BettingFraudBranch.Success => state == ConversationState.BigReward,
            BettingFraudBranch.Fail => state == ConversationState.SecondMinorOffense,
            BettingFraudBranch.NotFixed => state == ConversationState.MajorOffense && !quest._counterOfferAccepted,
            BettingFraudBranch.CounterOffer => state == ConversationState.MajorOffense && quest._counterOfferAccepted &&
                quest._counterOfferNotable != null,
            _ => false,
        };

        if (!allowed)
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
}
