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
    private const int BaseRequiredTroops = 12;
    private const int SkilledRequiredTroops = 6;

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
    public void AreValid_AcceptsTheCountLoweredByASkilledCompanion()
    {
        Assert.True(AreValid(SkilledLeadership, SkilledRequiredTroops));
    }

    [Fact]
    public void AreValid_RejectsTheBaseCountWhenAWeakCompanionRaisesIt()
    {
        Assert.False(AreValid(WeakLeadership, BaseRequiredTroops));
    }

    private bool AreValid(int companionLeadership, int sentTroops)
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

            var sent = TroopRoster.CreateDummyTroopRoster();

            using (new IssueDifficultyOverride(Difficulty))
            {
                ScaledIssue issue;
                using (new AllowedThread())
                {
                    issue = new ScaledIssue(notable);
                    companion.SetSkillValue(DefaultSkills.Leadership, companionLeadership);
                    companion.SetSkillValue(DefaultSkills.Roguery, 0);
                    troop.Level = TroopLevel;
                    troop.UpgradeTargets = Array.Empty<CharacterObject>();
                    Assert.True(troop.Tier >= RequiredTroopTier);

                    Assert.Equal(BaseRequiredTroops, issue.AlternativeSolutionBaseNeededMenCount);

                    sent.AddToCounts(companion.CharacterObject, 1);
                    sent.AddToCounts(troop, sentTroops);
                }

                var validator = Server.Resolve<IAlternativeSolutionTroopValidator>();
                result = validator.AreValid(issue, validator.ToData(sent));
            }
        });

        return result;
    }
}
