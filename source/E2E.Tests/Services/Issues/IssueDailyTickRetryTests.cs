using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Visibility;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>The server daily tick retries failed endings before publishing <see cref="IssueManagerDailyTicked"/>, even if another issue throws.</summary>
public class IssueDailyTickRetryTests : IDisposable
{
    private static readonly MethodBase TroopReturnMethod =
        AccessTools.Method(typeof(IssueManager), nameof(IssueManager.MakeAlternativeTroopsReturn));

    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly Dictionary<string, TextObject> textVariables;
    private readonly List<IssueBase.IssueUpdateDetails> updates = new();

    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(environment.Server);

    public IssueDailyTickRetryTests(ITestOutputHelper output)
    {
        lock (GameInstance.@lock)
            textVariables = new Dictionary<string, TextObject>(MBTextManager.TextContext._variables);
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment);
        scenario.SendTroops(environment.CreateRegisteredObject<Hero>(), environment.CreateRegisteredObject<CharacterObject>());
        scenario.Server.Call(() =>
        {
            var issue = scenario.Server.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
            issue._failureChance = 1f;
            issue.AlternativeSolutionReturnTimeForTroops = CampaignTime.DaysFromNow(-1f);
        });
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                    Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
                }
            });
        }
    }

    public void Dispose()
    {
        try
        {
            environment.Dispose();
        }
        finally
        {
            lock (GameInstance.@lock)
            {
                MBTextManager.TextContext._variables.Clear();
                foreach (var variable in textVariables)
                    MBTextManager.TextContext._variables.Add(variable.Key, variable.Value);
            }
        }
    }

    [Fact]
    public void FailedEndingStillRetriesWhenAnotherIssueThrowsInDailyTick()
    {
        var otherGiverId = environment.CreateRegisteredObject<Hero>();
        var expectedError = new InvalidOperationException("Other issue tick failed");
        StageFailedEndingWaitingForDailyRetry();

        scenario.Server.InternalMessages.Clear();
        Exception? tickError = null;
        scenario.Server.Call(() =>
        {
            var otherGiver = scenario.Server.GetRegisteredObject<Hero>(otherGiverId);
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
        environment.FlushCoalescer();

        Assert.Same(expectedError, tickError);
        Assert.Empty(scenario.Server.InternalMessages.GetMessages<IssueManagerDailyTicked>());
        AssertEndedAfterRetry();
    }

    [Fact]
    public void SuccessfulDailyTickRetriesFailedEndingBeforePublishingIssueManagerDailyTicked()
    {
        StageFailedEndingWaitingForDailyRetry();

        var inManagerAtPublish = new List<bool>();
        Action<MessagePayload<IssueManagerDailyTicked>> onDailyTicked = _ =>
        {
            inManagerAtPublish.Add(Campaign.Current.IssueManager.Issues.ContainsKey(
                scenario.Server.GetRegisteredObject<Hero>(scenario.NotableId)));
        };

        var broker = scenario.Server.Resolve<IMessageBroker>();
        broker.Subscribe(onDailyTicked);
        try
        {
            scenario.Server.Call(() => Campaign.Current.IssueManager.DailyTick());
        }
        finally
        {
            broker.Unsubscribe(onDailyTicked);
        }
        environment.FlushCoalescer();

        Assert.False(Assert.Single(inManagerAtPublish));
        AssertEndedAfterRetry();
    }

    private void StageFailedEndingWaitingForDailyRetry()
    {
        scenario.FailCompanionTeleports(this, throwingTeleports: 1);

        scenario.Server.Call(() =>
        {
            using var throwingMethods = new ThrowingMethodsScope(TroopReturnMethod);
            CampaignEvents.OnIssueUpdatedEvent.AddNonSerializedListener(this, (_, detail, _) => updates.Add(detail));
            scenario.Server.GetRegisteredObject<Hero>(scenario.NotableId).Issue.CompleteIssueWithAlternativeSolution();
        });
        environment.FlushCoalescer();

        scenario.Server.Call(() => Assert.True(Campaign.Current.IssueManager.Issues.ContainsKey(
            scenario.Server.GetRegisteredObject<Hero>(scenario.NotableId))));
        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    private void AssertEndedAfterRetry()
    {
        Assert.Equal(IssueBase.IssueUpdateDetails.SentTroopsFailedQuest, Assert.Single(updates));
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                Assert.Null(instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
                Assert.False(instance.Resolve<IIssueOwnershipRegistry>().TryGetOwner(scenario.NotableId, QuestScenario.IssueId, out _));
            });
        }
        Assert.Equal(IssueOutcome.AlternativeSolution,
            Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(IssueBase.IssueUpdateDetails.SentTroopsFailedQuest,
            Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionJournal>()).Ending);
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
