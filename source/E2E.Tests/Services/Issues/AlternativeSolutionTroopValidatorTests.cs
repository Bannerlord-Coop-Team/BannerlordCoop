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

    [Theory]
    [InlineData(240, true)]
    [InlineData(60, false)]
    public void AreValid_ScalesTheRequiredTroopsByTheSentCompanion(int companionLeadership, bool expected)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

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
                troop.Level = 15;
                troop.UpgradeTargets = Array.Empty<CharacterObject>();
                Assert.True(troop.Tier >= 2);

                using (new IssueDifficultyOverride(Difficulty))
                {
                    baseCount = issue.AlternativeSolutionBaseNeededMenCount;
                    scaledCount = Campaign.Current.Models.IssueModel.GetTroopsRequiredForHero(companion, issue);
                }

                sent.AddToCounts(companion.CharacterObject, 1);
                sent.AddToCounts(troop, expected ? scaledCount : baseCount);
            }

            Assert.NotEqual(baseCount, scaledCount);

            var validator = Server.Resolve<IAlternativeSolutionTroopValidator>();
            using (new IssueDifficultyOverride(Difficulty))
            {
                Assert.Equal(expected, validator.AreValid(issue, validator.ToData(sent)));
            }

            Assert.Equal(0, issue.AlternativeSolutionSentTroops.TotalManCount);
        });
    }
}
