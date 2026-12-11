using GameInterface.Services.Issues.Quests.BettingFraud;
using Xunit;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Tests.Services.Issues;

public class BettingFraudTournamentHandlerTests
{
    [Theory]
    [InlineData(Quest.TournamentFixCount - 1, "notable", true)]
    [InlineData(Quest.TournamentFixCount - 1, null, false)]
    [InlineData(0, "notable", false)]
    [InlineData(Quest.TournamentFixCount - 2, "notable", false)]
    public void ACounterOfferIsAcceptedOnlyForTheLastFix(int fixedTournamentCount, string counterOfferNotableId, bool expected)
    {
        Assert.Equal(expected, BettingFraudTournamentHandler.AcceptsCounterOffer(fixedTournamentCount, counterOfferNotableId));
    }
}
