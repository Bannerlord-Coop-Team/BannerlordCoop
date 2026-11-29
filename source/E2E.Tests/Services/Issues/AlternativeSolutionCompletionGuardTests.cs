using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>An alternative solution whose completion throws applies its outcome once and ends, instead of again on every tick.</summary>
public class AlternativeSolutionCompletionGuardTests : IDisposable
{
    private readonly DueTroopMission mission;

    private QuestScenario Scenario => mission.Scenario;

    public AlternativeSolutionCompletionGuardTests(ITestOutputHelper output) => mission = new DueTroopMission(output);

    public void Dispose() => mission.Dispose();

    [Fact]
    public void CompanionWhoseDeathAlreadyRanStaysBehindAndTheTroopsReturnOnce()
    {
        using var nativeState = new NativeHeroStateScope();
        Scenario.Server.Call(() =>
        {
            var companion = Scenario.Server.GetRegisteredObject<Hero>(mission.CompanionId);
            using (new AllowedThread())
            {
                companion.SetBirthDay(CampaignTime.YearsFromNow(-30f));
                companion._defaultAge = 30f;
                // What vanilla's death clears, while the hero stays Disabled on the mission like in #4887
                companion.OnDeath();
            }
            new CharacterDevelopmentCampaignBehavior().RegisterEvents();
            Assert.False(companion.IsChild);
            Assert.Null(companion.HeroDeveloper);
            Assert.Equal(Hero.CharacterStates.Disabled, companion.HeroState);
        });

        var errors = TickThreeDays();

        // Each tick on development throws the report's NRE from CharacterDevelopmentCampaignBehavior.OnHeroActivated
        Assert.Empty(errors);
        mission.AssertEndedOnce();
        Scenario.Server.Call(() =>
        {
            var companion = Scenario.Server.GetRegisteredObject<Hero>(mission.CompanionId);
            var roster = Scenario.Server.GetRegisteredObject<MobileParty>(Scenario.OwnerPartyId).MemberRoster;
            Assert.Equal(Hero.CharacterStates.Disabled, companion.HeroState);
            Assert.Equal(0, roster.GetTroopCount(companion.CharacterObject));
            Assert.Equal(3, roster.GetTroopCount(Scenario.Server.GetRegisteredObject<CharacterObject>(mission.TroopId)));
        });
    }

    [Fact]
    public void ThrowingTroopReturnEndsTheMissionOnceAndFreesTheCompanionBeforeTheDailyRetry()
    {
        Assert.Empty(CompleteWithoutDailyTickRetry(DueTroopMission.TroopReturnMethod));
        AssertManagerAndAnnouncements(inManager: false, announcements: 1);
        AssertCompanionState(Hero.CharacterStates.Active);

        Assert.Empty(TickThreeDays(DueTroopMission.TroopReturnMethod));
        mission.AssertEndedOnce();
        AssertCompanionState(Hero.CharacterStates.Active);
    }

    // A teleport listener that throws once is retried, one that always throws ends in the last-resort deactivation
    [Theory]
    [InlineData(1, Hero.CharacterStates.Active)]
    [InlineData(int.MaxValue, Hero.CharacterStates.Disabled)]
    public void DirectCompletion_CompanionReleaseThatThrowsWaitsForTheDailyRetry(int throwingTeleports,
        Hero.CharacterStates companionAfterRetry)
    {
        var teleports = Scenario.FailCompanionTeleports(this, throwingTeleports);

        Assert.Empty(CompleteWithoutDailyTickRetry(DueTroopMission.TroopReturnMethod));
        // Deactivating it now would leave the companion disabled with no retry left
        AssertManagerAndAnnouncements(inManager: true, announcements: 0);
        AssertCompanionState(Hero.CharacterStates.Disabled);

        Assert.Empty(TickThreeDays(DueTroopMission.TroopReturnMethod));
        AssertManagerAndAnnouncements(inManager: false, announcements: 1);
        mission.AssertEndedOnce();
        AssertCompanionState(companionAfterRetry);
        Assert.Equal(2, teleports());
    }

    // A due troop mission failing inside DailyTick must wait for the next day instead of force-removing on the same tick
    [Theory]
    [InlineData(1, Hero.CharacterStates.Active)]
    [InlineData(int.MaxValue, Hero.CharacterStates.Disabled)]
    public void DueMissionInDailyTick_CompanionReleaseThatThrowsWaitsForNextDailyTick(int throwingTeleports,
        Hero.CharacterStates companionAfterRetry)
    {
        var teleports = Scenario.FailCompanionTeleports(this, throwingTeleports);

        Assert.Empty(TickDays(1, DueTroopMission.TroopReturnMethod));
        AssertManagerAndAnnouncements(inManager: true, announcements: 0);
        AssertCompanionState(Hero.CharacterStates.Disabled);
        Assert.Equal(1, teleports());

        Assert.Empty(TickDays(1, DueTroopMission.TroopReturnMethod));
        AssertManagerAndAnnouncements(inManager: false, announcements: 1);
        mission.AssertEndedOnce();
        AssertCompanionState(companionAfterRetry);
        Assert.Equal(2, teleports());
    }

    // An early consequence throws before vanilla writes the ending, so the row ends as a cancel with the troops back
    [Fact]
    public void ConsequenceThatThrowsEndsTheOwnersRowOnceAsACancel() =>
        AssertTheOwnersRowEndsOnce(
            () => TickThreeDays(AccessTools.Method(typeof(IssueBase), nameof(IssueBase.AlternativeSolutionEndWithFailureConsequence))),
            IssueBase.IssueUpdateDetails.IssueCancel, "Your troops have returned from their mission.");

    [Fact]
    public void EndingListenerThatThrowsEndsTheOwnersRowOnceWithTheSentEnding() =>
        AssertTheOwnersRowEndsOnce(() =>
        {
            // Added after the journal listener so it runs before it, once the owner was already sent the ending
            Scenario.Server.Call(() => CampaignEvents.OnIssueUpdatedEvent.AddNonSerializedListener(this, (_, detail, _) =>
            {
                if (detail == IssueBase.IssueUpdateDetails.SentTroopsFailedQuest) ThrowingMethodsScope.Throw();
            }));
            return TickThreeDays();
        }, IssueBase.IssueUpdateDetails.SentTroopsFailedQuest, "has failed to resolve the matter");

    [Fact]
    public void CompanionActivationThatThrowsRestoresTheSurvivingTroopsAndKeepsTheSentEnding()
    {
        using var nativeState = new NativeHeroStateScope();
        var activations = 0;
        AssertTheOwnersRowEndsOnce(() =>
        {
            Scenario.Server.Call(() =>
            {
                var companion = Scenario.Server.GetRegisteredObject<Hero>(mission.CompanionId);
                CampaignEvents.OnHeroActivatedEvent.AddNonSerializedListener(this, (hero, _) =>
                {
                    if (!ReferenceEquals(hero, companion)) return;
                    activations++;
                    ThrowingMethodsScope.Throw();
                });
            });
            return TickThreeDays();
        }, IssueBase.IssueUpdateDetails.SentTroopsFailedQuest, "has failed to resolve the matter");
        Assert.Equal(1, activations);
        Scenario.Server.Call(() =>
        {
            var companion = Scenario.Server.GetRegisteredObject<Hero>(mission.CompanionId);
            var owner = Scenario.Server.GetRegisteredObject<MobileParty>(Scenario.OwnerPartyId);
            Assert.True(companion.IsActive);
            Assert.Equal(1, owner.MemberRoster.GetTroopCount(companion.CharacterObject));
        });
    }

    // A postfix throw stands in for a listener failing inside MemberRoster.Add after troops have landed.
    [Fact]
    public void FailureAfterTheRosterTransferDoesNotReturnTheTroopsAgain() =>
        AssertTheOwnersRowEndsOnce(
            () => TickDays(3, () => ThrowingMethodsScope.After(DueTroopMission.TroopReturnMethod)),
            IssueBase.IssueUpdateDetails.SentTroopsFailedQuest, "has failed to resolve the matter");

    // The owner accepted with an open journal row on the server and on its client, then the daily ticks run with the fault
    private void AssertTheOwnersRowEndsOnce(Func<List<Exception>> tickWithFault, IssueBase.IssueUpdateDetails ending,
        string lastLine)
    {
        var instances = new[] { Scenario.Server, Scenario.ClientA };
        var accepted = new Dictionary<EnvironmentInstance, string[]>();
        foreach (var instance in instances)
        {
            instance.Call(() =>
            {
                var issue = instance.GetRegisteredObject<Hero>(Scenario.NotableId).Issue;
                var owner = instance.GetRegisteredObject<Hero>(Scenario.OwnerHeroId);
                new JournalLogsCampaignBehavior().RegisterEvents();
                using (new AllowedThread()) issue.IsTriedToSolveBefore = true;
                using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
                {
                    issue.AddLog(new JournalLog(CampaignTime.Now, new TextObject("Troops sent to resolve the issue.")));
                    CampaignEventDispatcher.Instance.OnIssueUpdated(issue, IssueBase.IssueUpdateDetails.PlayerSentTroopsToQuest, owner);
                }
                var archive = Assert.Single(Campaign.Current.LogEntryHistory.GetGameActionLogs<JournalLogEntry>(entry => entry.IsRelatedTo(issue)));
                Assert.False(archive.IsEnded());
                accepted[instance] = archive.GetEntries().Select(entry => entry.LogText.ToString()).ToArray();
            });
        }

        var errors = tickWithFault();

        Assert.Empty(errors);
        Assert.Equal(ending, Assert.Single(mission.Updates));
        Assert.Equal(ending, Assert.Single(Scenario.Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionJournal>()).Ending);
        Assert.Single(Scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        // Three surviving troops return once even when vanilla's ending throws.
        Scenario.Server.Call(() => Assert.Equal(3,
            Scenario.Server.GetRegisteredObject<MobileParty>(Scenario.OwnerPartyId).MemberRoster.GetTroopCount(
                Scenario.Server.GetRegisteredObject<CharacterObject>(mission.TroopId))));
        // The owner's row keeps the acceptance and gains the ending's last line once
        foreach (var instance in instances)
        {
            instance.Call(() =>
            {
                var archive = Assert.Single(Campaign.Current.LogEntryHistory.GetGameActionLogs<JournalLogEntry>(
                    entry => entry._relatedObjectIds.Contains(QuestScenario.IssueId)));
                Assert.True(archive.IsEnded());
                Assert.Equal(ending, archive._lastIssueStatus);
                var entries = archive.GetEntries().Select(entry => entry.LogText.ToString()).ToArray();
                Assert.Equal(accepted[instance], entries.Take(accepted[instance].Length));
                Assert.Contains(lastLine, entries.Last());
                Assert.Single(entries, line => line.Contains(lastLine));
                Assert.Equal(entries.Length, entries.Distinct().Count());
            });
        }
    }

    private List<Exception> TickThreeDays(params MethodBase[] throwing) => TickDays(3, throwing);

    private List<Exception> TickDays(int days, params MethodBase[] throwing) =>
        TickDays(days, () => new ThrowingMethodsScope(throwing));

    private List<Exception> TickDays(int days, Func<IDisposable> injectFailure)
    {
        var errors = new List<Exception>();
        Scenario.Server.Call(() =>
        {
            using var failure = injectFailure();
            mission.ListenForUpdates();
            for (var day = 0; day < days; day++)
            {
                try
                {
                    Campaign.Current.IssueManager.DailyTick();
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            }
        });
        mission.Environment.FlushCoalescer();
        return errors;
    }

    // Runs the troop completion the server's daily tick runs, without the daily tick's retry of failed endings
    private List<Exception> CompleteWithoutDailyTickRetry(params MethodBase[] throwing)
    {
        var errors = new List<Exception>();
        Scenario.Server.Call(() =>
        {
            using var throwingMethods = new ThrowingMethodsScope(throwing);
            mission.ListenForUpdates();
            try
            {
                Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId).Issue.CompleteIssueWithAlternativeSolution();
            }
            catch (Exception e)
            {
                errors.Add(e);
            }
        });
        mission.Environment.FlushCoalescer();
        return errors;
    }

    private void AssertManagerAndAnnouncements(bool inManager, int announcements)
    {
        Scenario.Server.Call(() => Assert.Equal(inManager, Campaign.Current.IssueManager.Issues.ContainsKey(
            Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId))));
        Assert.Equal(announcements, Scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>().Count());
    }

    private void AssertCompanionState(Hero.CharacterStates state) =>
        Scenario.Server.Call(() => Assert.Equal(state, Scenario.Server.GetRegisteredObject<Hero>(mission.CompanionId).HeroState));
}
