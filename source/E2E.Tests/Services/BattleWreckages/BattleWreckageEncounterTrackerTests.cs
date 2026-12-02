using Common.Util;
using GameInterface.Services.BattleWreckages;
using GameInterface.Services.BattleWreckages.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Xunit.Abstractions;

namespace E2E.Tests.Services.BattleWreckages;

/// <summary>
/// Which encounters hold a wreckage and which have expired. CampaignTime's hour length comes from a running campaign,
/// so these run in the E2E environment, with explicit times and no clock patch.
/// </summary>
public class BattleWreckageEncounterTrackerTests : BattleWreckageTestBase
{
    // Non-zero, because a zero LastInteractionTime means the encounter was never interrupted
    private static readonly CampaignTime StartTime = new CampaignTime(1_000_000_000L);

    private readonly BattleWreckageEncounterTracker tracker = new BattleWreckageEncounterTracker();

    public BattleWreckageEncounterTrackerTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void GetExpiredEncounters_ReturnsOnlyInterruptsOlderThanTheExpiryWindow()
    {
        Server.Call(() =>
        {
            var expired = CreateRunningEncounter(ObjectHelper.SkipConstructor<BattleWreckage>());
            var recent = CreateRunningEncounter(ObjectHelper.SkipConstructor<BattleWreckage>());
            var running = CreateRunningEncounter(ObjectHelper.SkipConstructor<BattleWreckage>());
            tracker.AddEncounter(expired);
            tracker.AddEncounter(recent);
            tracker.AddEncounter(running);

            expired.Interrupt(StartTime);
            recent.Interrupt(StartTime + CampaignTime.Hours(2));
            var now = StartTime + CampaignTime.Hours(BattleWreckageCampaignBehavior.InterruptedSnapshotExpiryAsHours + 1);

            Assert.Same(expired, Assert.Single(tracker.GetExpiredEncounters(now)));
        });
    }

    [Fact]
    public void GetHolders_ReturnsOtherPlayersAtTheWreckageInterruptedOrNot()
    {
        Server.Call(() =>
        {
            var battleWreckage = ObjectHelper.SkipConstructor<BattleWreckage>();
            var self = CreateRunningEncounter(battleWreckage);
            var interrupted = CreateRunningEncounter(battleWreckage);
            var elsewhere = CreateRunningEncounter(ObjectHelper.SkipConstructor<BattleWreckage>());
            tracker.AddEncounter(self);
            tracker.AddEncounter(interrupted);
            tracker.AddEncounter(elsewhere);

            interrupted.Interrupt(StartTime);

            Assert.Same(interrupted, Assert.Single(tracker.GetHolders(battleWreckage, except: self.Hero)));
            Assert.True(tracker.IsHeld(battleWreckage));
            Assert.False(tracker.IsHeld(ObjectHelper.SkipConstructor<BattleWreckage>()));
        });
    }

    private static BattleWreckageEncounter CreateRunningEncounter(BattleWreckage battleWreckage)
    {
        var encounter = new BattleWreckageEncounter(ObjectHelper.SkipConstructor<Hero>(), battleWreckage, CampaignTime.Hours(10));
        encounter.Start(StartTime);
        return encounter;
    }
}
