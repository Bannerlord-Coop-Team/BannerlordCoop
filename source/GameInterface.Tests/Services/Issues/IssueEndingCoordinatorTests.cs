using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.ObjectManager;
using Moq;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Xunit;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks the order of the ending steps through the vanilla adapter, without Harmony.</summary>
public class IssueEndingCoordinatorTests
{
    private const string GiverId = "giver";

    private readonly List<string> steps = new();
    private readonly Mock<IMessageBroker> broker = new();
    private readonly Mock<IIssueDismisser> issueDismisser = new();
    private readonly Mock<IIssueJournalCloser> journalCloser = new();
    private readonly Mock<IIssueEndingClaimRegistry> claims = new();
    private readonly Mock<IQuestTypeRegistry> registry = new();
    private readonly IssueEndingCoordinator coordinator;
    private readonly Issue issue = ObjectHelper.SkipConstructor<Issue>();

    public IssueEndingCoordinatorTests()
    {
        issue.StringId = "issue_1";
        issue._issueState = IssueBase.IssueState.SolvingWithAlternativeSolution;

        var giverId = GiverId;
        var objects = new Mock<IObjectManager>();
        objects.Setup(value => value.TryGetIdWithLogging(It.IsAny<Hero>(), out giverId)).Returns(true);
        var ownership = new Mock<IIssueOwnershipRegistry>();
        ownership.Setup(value => value.Remove(GiverId, issue.StringId)).Callback(() => steps.Add("drop owner"));
        broker.Setup(value => value.Publish(It.IsAny<object>(), It.IsAny<IssueOutcomeObserved>()))
            .Callback(() => steps.Add("announce"));
        claims.Setup(value => value.Get(issue)).Returns(new IssueEndingClaim());

        issueDismisser.Setup(value => value.ReturnTroops(issue)).Callback(() => steps.Add("return troops"));
        issueDismisser.Setup(value => value.Dismiss(issue)).Callback(() => steps.Add("dismiss"));
        issueDismisser.Setup(value => value.ForceRemove(issue)).Callback(() => steps.Add("force remove"));
        journalCloser.Setup(value => value.AddTroopsReturnedLog(issue)).Callback(() => steps.Add("troops returned log"));
        journalCloser.Setup(value => value.SendCancel(issue)).Callback(() => steps.Add("send cancel"));
        journalCloser.Setup(value => value.CloseJournal(issue, IssueBase.IssueUpdateDetails.IssueCancel))
            .Callback(() => steps.Add("close journal"));
        journalCloser.Setup(value => value.CancelOwnerJournal(issue)).Callback(() => steps.Add("cancel owner journal"));
        journalCloser.Setup(value => value.DropUnfinishedJournal(issue)).Callback(() => steps.Add("drop journal"));

        coordinator = new IssueEndingCoordinator(broker.Object, ownership.Object, objects.Object, issueDismisser.Object,
            journalCloser.Object, claims.Object, registry.Object);
    }

    [Fact]
    public void TroopEndingAsOwnerReturnsTheTroopsFirstAndAnnouncesOnceTheIssueLeftTheManager()
    {
        var owner = new Mock<IDisposable>();
        owner.Setup(value => value.Dispose()).Callback(() => steps.Add("dispose owner"));
        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(false);

        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), owner.Object);

        Assert.Equal(new[]
        {
            "return troops", "troops returned log", "send cancel", "ending", "drop owner", "close journal", "announce",
            "dispose owner",
        }, steps);
    }

    [Fact]
    public void AnnounceIfEndedPublishesOnceOnlyAfterTheIssueLeavesTheManager()
    {
        issueDismisser.SetupSequence(value => value.IsInManager(issue)).Returns(true).Returns(false).Returns(false);

        coordinator.AnnounceIfEnded(issue, IssueOutcome.QuestCancel);
        Assert.Empty(steps);

        coordinator.AnnounceIfEnded(issue, IssueOutcome.QuestCancel);
        coordinator.AnnounceIfEnded(issue, IssueOutcome.QuestCancel);
        Assert.Equal(new[] { "announce" }, steps);

        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), Mock.Of<IDisposable>());
        Assert.Single(steps, step => step == "announce");
    }

    [Fact]
    public void ReenteringEndAsOwnerDuringTroopReturnIsIgnored()
    {
        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(false);
        issueDismisser.Setup(value => value.ReturnTroops(issue)).Callback(() =>
        {
            steps.Add("return troops");
            coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("nested ending"), Mock.Of<IDisposable>());
        });

        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), Mock.Of<IDisposable>());

        Assert.Equal(new[]
        {
            "return troops", "troops returned log", "send cancel", "ending", "drop owner", "close journal", "announce",
        }, steps);
    }

    [Fact]
    public void TroopReturnThatThrowsSkipsOnlyItsLogAndEveryLaterStepStillRuns()
    {
        issueDismisser.Setup(value => value.ReturnTroops(issue)).Throws(new InvalidOperationException("Stubbed failure"));
        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(false);

        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), Mock.Of<IDisposable>());

        Assert.Equal(new[] { "send cancel", "ending", "drop owner", "close journal", "announce" }, steps);
    }

    [Fact]
    public void EndingThatLeavesTheIssueInTheManagerIsAnnouncedOnlyByTheDailyRetry()
    {
        issueDismisser.SetupSequence(value => value.IsInManager(issue)).Returns(true).Returns(false);

        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), Mock.Of<IDisposable>());
        Assert.DoesNotContain("announce", steps);

        steps.Clear();
        coordinator.RetryFailedEndings();
        coordinator.RetryFailedEndings();

        // The retry takes it out without running the ending again, and only the first retry finds it
        Assert.Equal(new[] { "force remove", "drop owner", "drop journal", "announce" }, steps);
    }

    [Fact]
    public void AnnounceOrQueueIssueRemovalQueuesDailyRetryWhenIssueStaysInManager()
    {
        issueDismisser.SetupSequence(value => value.IsInManager(issue)).Returns(true).Returns(false);

        coordinator.AnnounceOrQueueIssueRemoval(issue, IssueOutcome.QuestTimeOut);
        Assert.Empty(steps);

        coordinator.RetryFailedEndings();
        coordinator.RetryFailedEndings();

        Assert.Equal(new[] { "force remove", "drop owner", "drop journal", "announce" }, steps);
        broker.Verify(value => value.Publish(issue, It.Is<IssueOutcomeObserved>(observed => observed.Outcome == IssueOutcome.QuestTimeOut)), Times.Once);
    }

    [Fact]
    public void RetryFailedEndingsWithSnapshotSkipsIssuesQueuedAfterSnapshot()
    {
        issueDismisser.SetupSequence(value => value.IsInManager(issue)).Returns(true).Returns(false);

        var snapshotBeforeTick = coordinator.SnapshotFailedEndings();
        coordinator.EndAsOwner(issue, IssueOutcome.QuestCancel, () => steps.Add("ending"), Mock.Of<IDisposable>());
        steps.Clear();

        coordinator.RetryFailedEndings(snapshotBeforeTick);
        Assert.Empty(steps);

        coordinator.RetryFailedEndings(coordinator.SnapshotFailedEndings());
        Assert.Equal(new[] { "force remove", "drop owner", "drop journal", "announce" }, steps);
    }

    [Fact]
    public void EndAfterThrowReturnsNullAndDismissesWhenOwnerScopeWasOpened()
    {
        var owner = new Mock<IDisposable>();
        owner.Setup(value => value.Dispose()).Callback(() => steps.Add("dispose owner"));
        issueDismisser.Setup(value => value.IsInManager(issue)).Returns(false);

        var result = coordinator.EndAfterThrow(issue, IssueOutcome.AlternativeSolution, owner.Object, new InvalidOperationException("boom"));

        Assert.Null(result);
        Assert.Equal(new[]
        {
            "return troops", "troops returned log", "send cancel", "dismiss", "drop owner", "close journal", "announce",
            "dispose owner",
        }, steps);
    }

    [Fact]
    public void EndAfterThrowDisposesOwnerAndReturnsExceptionWhenNoThrowOrNoOwnerScope()
    {
        var owner = new Mock<IDisposable>();
        var boom = new InvalidOperationException("boom");

        Assert.Null(coordinator.EndAfterThrow(issue, IssueOutcome.QuestCancel, owner.Object, null));
        owner.Verify(value => value.Dispose(), Times.Once);
        Assert.Same(boom, coordinator.EndAfterThrow(issue, IssueOutcome.QuestCancel, null, boom));
        Assert.Empty(steps);
    }

    [Fact]
    public void BeforeTroopReturnNotesClaimLeavesDeadCompanionsAndHonorsQuestOverride()
    {
        claims.Setup(value => value.NoteTroopReturn(issue)).Callback(() => steps.Add("note return"));
        issueDismisser.Setup(value => value.LeaveBehindDeadCompanions(issue)).Callback(() => steps.Add("leave dead companions"));
        var customReturn = new Mock<IQuestTypeDescriptor>();
        var troopReturn = customReturn.As<ITroopReturnDescriptor>();
        troopReturn.Setup(value => value.ReturnTroops(issue)).Callback(() => steps.Add("quest return")).Returns(true);
        IQuestTypeDescriptor descriptor = customReturn.Object;
        registry.Setup(value => value.TryGet(typeof(Issue), out descriptor)).Returns(true);

        var runVanilla = coordinator.BeforeTroopReturn(issue);

        Assert.False(runVanilla);
        Assert.Equal(new[] { "note return", "leave dead companions", "quest return" }, steps);
    }
}
