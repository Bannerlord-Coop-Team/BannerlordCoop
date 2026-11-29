using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.Visibility;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>The server daily tick retries failed endings before publishing <see cref="IssueManagerDailyTicked"/>, even if another issue throws.</summary>
public class IssueDailyTickRetryTests : IDisposable
{
    private readonly DueTroopMission mission;
    private readonly List<IssueBase.IssueUpdateDetails> updates = new();

    private QuestScenario Scenario => mission.Scenario;

    public IssueDailyTickRetryTests(ITestOutputHelper output) => mission = new DueTroopMission(output);

    public void Dispose() => mission.Dispose();

    [Fact]
    public void FailedEndingStillRetriesWhenAnotherIssueThrowsInDailyTick()
    {
        var otherGiverId = mission.Environment.CreateRegisteredObject<Hero>();
        var expectedError = new InvalidOperationException("Other issue tick failed");
        StageFailedEndingWaitingForDailyRetry();

        Scenario.Server.InternalMessages.Clear();
        Exception? tickError = null;
        Scenario.Server.Call(() =>
        {
            var otherGiver = Scenario.Server.GetRegisteredObject<Hero>(otherGiverId);
            using (new AllowedThread())
                Campaign.Current.IssueManager._issues.Add(otherGiver, new ThrowingDailyTickIssue(otherGiver, expectedError));
            try
            {
                Campaign.Current.IssueManager.DailyTick();
            }
            catch (InvalidOperationException ex)
            {
                tickError = ex;
            }
            finally
            {
                using (new AllowedThread())
                    Campaign.Current.IssueManager._issues.Remove(otherGiver);
            }
        });
        mission.Environment.FlushCoalescer();

        Assert.Same(expectedError, tickError);
        Assert.Empty(Scenario.Server.InternalMessages.GetMessages<IssueManagerDailyTicked>());
        mission.AssertEndedOnce(updates);
    }

    [Fact]
    public void SuccessfulDailyTickRetriesFailedEndingBeforePublishingIssueManagerDailyTicked()
    {
        StageFailedEndingWaitingForDailyRetry();

        var inManagerAtPublish = new List<bool>();
        Action<MessagePayload<IssueManagerDailyTicked>> onDailyTicked = _ =>
        {
            inManagerAtPublish.Add(Campaign.Current.IssueManager.Issues.ContainsKey(
                Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId)));
        };

        var broker = Scenario.Server.Resolve<IMessageBroker>();
        broker.Subscribe(onDailyTicked);
        try
        {
            Scenario.Server.Call(() => Campaign.Current.IssueManager.DailyTick());
        }
        finally
        {
            broker.Unsubscribe(onDailyTicked);
        }
        mission.Environment.FlushCoalescer();

        Assert.False(Assert.Single(inManagerAtPublish));
        mission.AssertEndedOnce(updates);
    }

    private void StageFailedEndingWaitingForDailyRetry()
    {
        Scenario.FailCompanionTeleports(this, throwingTeleports: 1);

        Scenario.Server.Call(() =>
        {
            using var throwingMethods = new ThrowingMethodsScope(DueTroopMission.TroopReturnMethod);
            CampaignEvents.OnIssueUpdatedEvent.AddNonSerializedListener(this, (_, detail, _) => updates.Add(detail));
            Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId).Issue.CompleteIssueWithAlternativeSolution();
        });
        mission.Environment.FlushCoalescer();

        Scenario.Server.Call(() => Assert.True(Campaign.Current.IssueManager.Issues.ContainsKey(
            Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId))));
        Assert.Empty(Scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    /// <summary>An issue whose stay-alive check throws on daily tick to test retry handling.</summary>
    private sealed class ThrowingDailyTickIssue : GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue
    {
        private readonly Exception error;

        public ThrowingDailyTickIssue(Hero giver, Exception error) : base(giver, null)
        {
            StringId = "throwing_daily_tick_issue";
            this.error = error;
        }

        public override bool IssueStayAliveConditions() => throw error;
    }
}
