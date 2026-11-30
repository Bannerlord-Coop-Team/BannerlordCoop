using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using Moq;
using System.Collections.Generic;
using Xunit;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks when the dispatcher publishes a finished issue's outcome.</summary>
public class OutcomeDispatcherTests
{
    [Fact]
    public void AnnounceIfEndedPublishesOnceOnlyAfterTheIssueLeavesTheManager()
    {
        var issue = ObjectHelper.SkipConstructor<Issue>();
        var published = new List<IssueOutcomeObserved>();
        var broker = new Mock<IMessageBroker>();
        broker.Setup(value => value.Publish(It.IsAny<object>(), It.IsAny<IssueOutcomeObserved>()))
            .Callback<object, IssueOutcomeObserved>((_, message) => published.Add(message));
        var issueDismisser = new Mock<IIssueDismisser>();
        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(true);
        var dispatcher = new OutcomeDispatcher(broker.Object, Mock.Of<IQuestTypeRegistry>(),
            Mock.Of<IIssueOwnerResolver>(), issueDismisser.Object);

        dispatcher.AnnounceIfEnded(issue, IssueOutcome.QuestCancel, "giver");
        Assert.Empty(published);

        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(false);
        dispatcher.AnnounceIfEnded(issue, IssueOutcome.QuestCancel, "giver");
        dispatcher.AnnounceIfEnded(issue, IssueOutcome.QuestCancel, "giver");

        var announcement = Assert.Single(published);
        Assert.Same(issue, announcement.Issue);
        Assert.Equal(IssueOutcome.QuestCancel, announcement.Outcome);
        Assert.Equal("giver", announcement.IssueOwnerId);
    }
}
