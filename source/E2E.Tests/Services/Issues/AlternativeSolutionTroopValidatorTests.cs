using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit.Abstractions;
using ScaledIssue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssue;

namespace E2E.Tests.Services.Issues;

public class AlternativeSolutionTroopValidatorTests : IDisposable
{
    private const float Difficulty = 0.1f;
    private const int SkilledLeadership = 240;
    private const int WeakLeadership = 60;
    private const int TroopLevel = 15;
    private const int RequiredTroopTier = 2;

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;

    public AlternativeSolutionTroopValidatorTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void AreValid_AcceptsTheScaledCountForASkilledCompanion()
    {
        Assert.True(AreValidWithSentCount(SkilledLeadership, (baseCount, scaledCount) => scaledCount));
    }

    [Fact]
    public void AreValid_RejectsTheBaseCountForAWeakCompanion()
    {
        Assert.False(AreValidWithSentCount(WeakLeadership, (baseCount, scaledCount) => baseCount));
    }

    [Fact]
    public void AlternativeSolutionHero_IsOverriddenOnlyForTheValidatedIssue()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherNotableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(otherNotableId, out var otherNotable));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));

            ScaledIssue issue;
            ScaledIssue otherIssue;
            using (new AllowedThread())
            {
                issue = new ScaledIssue(notable);
                otherIssue = new ScaledIssue(otherNotable);
            }

            var otherHero = otherIssue.AlternativeSolutionHero;
            Assert.NotSame(companion, otherHero);

            using (Server.Resolve<IAlternativeSolutionHeroOverride>().Begin(issue, companion))
            {
                Assert.Same(companion, issue.AlternativeSolutionHero);
                Assert.Same(otherHero, otherIssue.AlternativeSolutionHero);
            }

            Assert.NotSame(companion, issue.AlternativeSolutionHero);
        });
    }

    private bool AreValidWithSentCount(int companionLeadership, Func<int, int, int> selectSentCount)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var result = false;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            ScaledIssue issue;
            var sent = TroopRoster.CreateDummyTroopRoster();
            int scaledCount;
            int baseCount;
            using (new AllowedThread())
            {
                issue = new ScaledIssue(notable);
                companion.SetSkillValue(DefaultSkills.Leadership, companionLeadership);
                companion.SetSkillValue(DefaultSkills.Roguery, 0);
                troop.Level = TroopLevel;
                troop.UpgradeTargets = Array.Empty<CharacterObject>();
                Assert.True(troop.Tier >= RequiredTroopTier);

                using (new IssueDifficultyOverride(Difficulty))
                {
                    baseCount = issue.AlternativeSolutionBaseNeededMenCount;
                    scaledCount = Campaign.Current.Models.IssueModel.GetTroopsRequiredForHero(companion, issue);
                }

                sent.AddToCounts(companion.CharacterObject, 1);
                sent.AddToCounts(troop, selectSentCount(baseCount, scaledCount));
            }

            Assert.NotEqual(baseCount, scaledCount);

            var validator = Server.Resolve<IAlternativeSolutionTroopValidator>();
            using (new IssueDifficultyOverride(Difficulty))
            {
                result = validator.AreValid(issue, validator.ToData(sent));
            }
        });

        return result;
    }
}
