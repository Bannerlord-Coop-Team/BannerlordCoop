using GameInterface.Services.Issues.Quests.BettingFraud;
using Xunit;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;

namespace GameInterface.Tests.Services.Issues;

public class BettingFraudFinalizationProofStrategyTests
{
    [Theory]
    [InlineData((byte)BettingFraudBranch.Success, ConversationState.BigReward, false, false, true)]
    [InlineData((byte)BettingFraudBranch.Success, ConversationState.SmallReward, false, false, false)]
    [InlineData((byte)BettingFraudBranch.Success, ConversationState.MajorOffense, false, false, false)]
    [InlineData((byte)BettingFraudBranch.Fail, ConversationState.SecondMinorOffense, false, false, true)]
    [InlineData((byte)BettingFraudBranch.Fail, ConversationState.MinorOffense, false, false, false)]
    [InlineData((byte)BettingFraudBranch.Fail, ConversationState.MajorOffense, false, false, false)]
    [InlineData((byte)BettingFraudBranch.NotFixed, ConversationState.MajorOffense, false, false, true)]
    [InlineData((byte)BettingFraudBranch.NotFixed, ConversationState.MajorOffense, true, true, false)]
    [InlineData((byte)BettingFraudBranch.NotFixed, ConversationState.SmallReward, false, false, false)]
    [InlineData((byte)BettingFraudBranch.CounterOffer, ConversationState.MajorOffense, true, true, true)]
    [InlineData((byte)BettingFraudBranch.CounterOffer, ConversationState.MajorOffense, true, false, false)]
    [InlineData((byte)BettingFraudBranch.CounterOffer, ConversationState.MajorOffense, false, true, false)]
    [InlineData((byte)BettingFraudBranch.CounterOffer, ConversationState.SmallReward, true, true, false)]
    [InlineData((byte)99, ConversationState.MajorOffense, true, true, false)]
    public void ABranchIsAllowedOnlyFromTheStateThatLeadsToIt(byte branch, ConversationState state,
        bool counterOfferAccepted, bool hasCounterOfferNotable, bool allowed)
    {
        Assert.Equal(allowed, BettingFraudFinalizationProofStrategy.IsBranchAllowed((BettingFraudBranch)branch, state, counterOfferAccepted,
            hasCounterOfferNotable));
    }
}
