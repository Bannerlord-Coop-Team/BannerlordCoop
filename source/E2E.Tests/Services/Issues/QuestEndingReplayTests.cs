using Common.Util;
using E2E.Tests.Environment;
using GameInterface.Registry.Messages;
using GameInterface.Services.Issues.Framework.Finalization;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

public class QuestEndingReplayTests : IDisposable
{
    private readonly QuestScenario scenario;

    private E2ETestEnvironment TestEnvironment { get; }

    public QuestEndingReplayTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(TestEnvironment);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void AClientDoesNotEndARegisteredQuestOutsideTheReplayOfTheServersEnding()
    {
        var quest = scenario.AttachQuest(scenario.ClientA);

        scenario.ClientA.Call(() =>
        {
            using (new AllowedThread())
            {
                quest.CompleteQuestWithCancel();
            }

            Assert.False(quest.IsFinalized);
        });

        Assert.Empty(scenario.ClientA.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
    }

    [Fact]
    public void AClientEndsARegisteredQuestWhenReplayingTheServersEnding()
    {
        var quest = scenario.AttachQuest(scenario.ClientA);

        scenario.ClientA.Call(() =>
        {
            using (new AllowedThread())
            using (new QuestEndingReplay())
            {
                quest.CompleteQuestWithCancel();
            }

            Assert.True(quest.IsFinalized);
        });
    }

    [Fact]
    public void AClientDoesNotEndAStaleRegisteredIssueOutsideTheReplayOfTheServersEnding()
    {
        scenario.ClientA.Call(() =>
        {
            Assert.True(scenario.ClientA.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
            var issue = notable.Issue;

            using (new AllowedThread())
            {
                issue.CompleteIssueWithStayAliveConditionsFailed();
            }

            Assert.False(issue._areIssueEffectsResolved);
        });
    }

    [Fact]
    public void AClientEndsAStaleRegisteredIssueWhenReplayingTheServersEnding()
    {
        scenario.ClientA.Call(() =>
        {
            Assert.True(scenario.ClientA.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
            var issue = notable.Issue;

            using (new AllowedThread())
            using (new QuestEndingReplay())
            {
                issue.CompleteIssueWithStayAliveConditionsFailed();
            }

            Assert.True(issue._areIssueEffectsResolved);
        });
    }

    [Fact]
    public void TheServerEndsAStaleIssueWithoutAQuestAndEveryMachineClearsIt()
    {
        scenario.Server.Call(() =>
        {
            Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
            notable.Issue.CompleteIssueWithStayAliveConditionsFailed();
        });

        var finalized = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal(IssueOutcome.IssueStayAliveFailed, finalized.Outcome);

        foreach (var instance in new[] { scenario.Server, scenario.ClientA, scenario.ClientB })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
                Assert.Null(notable.Issue);
            });
        }
    }

    [Fact]
    public void StartupFinalizesAnOwnerlessSavedQuestWithoutDispatchingAnotherCancellation()
    {
        var server = scenario.Server;
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var giver));
            var quest = new FinalizationProbeQuest(giver);
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            giver.Issue.IssueQuest = quest;
            Campaign.Current.QuestManager.OnQuestStarted(quest);
            var completions = 0;
            CampaignEvents.OnQuestCompletedEvent.AddNonSerializedListener(this, (_, _) => completions++);

            server.Resolve<IMessageBroker>().Publish(this, new AllGameObjectsRegistered());

            Assert.Null(giver.Issue);
            Assert.True(quest.GameplayFinalized);
            Assert.True(quest.IsFinalized);
            Assert.DoesNotContain(quest, Campaign.Current.QuestManager.Quests);
            Assert.Equal(0, completions);
        });
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DiscardedQuestCopiesRemoveListenersWithoutRunningGameplayFinalization(bool inQuestManager, bool owner)
    {
        scenario.ClientA.Call(() =>
        {
            Assert.True(scenario.ClientA.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var giver));
            var issue = giver.Issue;
            var quest = new FinalizationProbeQuest(giver);
            issue.IssueQuest = quest;
            if (inQuestManager) Campaign.Current.QuestManager._quests.Add(quest);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(quest, quest.OnHour);
            Assert.True(scenario.ClientA.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, owner ? QuestScenario.ControllerA : QuestScenario.ControllerB));

            scenario.ClientA.Resolve<IMessageBroker>().Publish(this,
                new NetworkIssueFinalized(scenario.NotableId, QuestScenario.IssueId, IssueOutcome.QuestCancel));

            Assert.Null(giver.Issue);
            Assert.True(quest.IsFinalized);
            Assert.Equal(owner && inQuestManager, quest.GameplayFinalized);
            Assert.DoesNotContain(quest, Campaign.Current.QuestManager.Quests);
            CampaignEventDispatcher.Instance.HourlyTick();
            Assert.Equal(0, quest.HourlyCalls);
        });
    }

    private sealed class FinalizationProbeQuest : UnstartedQuest
    {
        public bool GameplayFinalized { get; private set; }
        public int HourlyCalls { get; private set; }

        public FinalizationProbeQuest(Hero giver) : base("finalization_probe", giver)
        {
        }

        public void OnHour()
        {
            HourlyCalls++;
        }

        public override void OnFinalize()
        {
            GameplayFinalized = true;
        }
    }
}
