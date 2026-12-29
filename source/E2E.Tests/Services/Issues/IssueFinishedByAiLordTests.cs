using E2E.Tests.Environment;
using GameInterface.Services.Issues.Framework.Finalization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

public class IssueFinishedByAiLordTests : IDisposable
{
    private readonly QuestScenario scenario;

    private E2ETestEnvironment TestEnvironment { get; }

    public IssueFinishedByAiLordTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(TestEnvironment);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void AnIssueFinishedByAnAiLordOnTheServerIsClearedOnEveryClient()
    {
        var aiLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        scenario.Server.Call(() =>
        {
            Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
            Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(aiLordId, out var aiLord));
            var settlement = scenario.Server.GetRegisteredObject<Settlement>(settlementId);
            settlement._notablesCache = new MBList<Hero> { notable };
            var behavior = new IssuesCampaignBehavior();
            var gameStarted = Campaign.Current.GameStarted;
            var random = Game.Current.RandomGenerator;
            try
            {
                Campaign.Current.GameStarted = true;
                // The first roll is below the 1% chance for a visiting lord to solve the issue.
                Game.Current.RandomGenerator = new MBFastRandom(9u);
                // A direct call misses the listener patched first, which can inline CompleteIssueWithAiLord.
                behavior.OnSettlementEntered(null, settlement, aiLord);
                Assert.Null(notable.Issue);
            }
            finally
            {
                Game.Current.RandomGenerator = random;
                Campaign.Current.GameStarted = gameStarted;
            }
        });

        var finalized = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal(IssueOutcome.IssueFinishedByAiLord, finalized.Outcome);
        Assert.Equal(QuestScenario.IssueId, finalized.IssueId);

        foreach (var instance in TestEnvironment.Clients)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
                Assert.Null(notable.Issue);
            });
        }
    }

    [Fact]
    public void AClientDoesNotFinishAnIssueWithAnAiLordOnItsOwn()
    {
        var aiLordId = TestEnvironment.CreateRegisteredObject<Hero>();

        scenario.ClientA.Call(() =>
        {
            Assert.True(scenario.ClientA.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var notable));
            Assert.True(scenario.ClientA.ObjectManager.TryGetObject<Hero>(aiLordId, out var aiLord));
            notable.Issue.CompleteIssueWithAiLord(aiLord);
            Assert.NotNull(notable.Issue);
        });

        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }
}
