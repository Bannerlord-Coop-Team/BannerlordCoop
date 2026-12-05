using GameInterface.Services.BattleWreckages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Xunit.Abstractions;

namespace E2E.Tests.Services.BattleWreckages;

/// <summary>
/// Which encounters have expired. CampaignTime's hour length comes from a running campaign,
/// so these run in the E2E environment, with explicit times and no clock patch.
/// </summary>
public class BattleWreckageEncounterTrackerTests : BattleWreckageTestBase
{
    private readonly BattleWreckageEncounterTracker tracker = new BattleWreckageEncounterTracker();

    public BattleWreckageEncounterTrackerTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void GetExpiredEncounters_ReturnsOnlyInterruptsOlderThanTheExpiryWindow()
    {
        Server.Call(() =>
        {
            var expired = CreateRunningEncounter(requiredHours: 10);
            var recent = CreateRunningEncounter(requiredHours: 10);
            var running = CreateRunningEncounter(requiredHours: 10);
            tracker.AddEncounter(expired);
            tracker.AddEncounter(recent);
            tracker.AddEncounter(running);

            expired.Interrupt(StartTime);
            recent.Interrupt(StartTime + CampaignTime.Hours(2));
            var now = StartTime + CampaignTime.Hours(BattleWreckageCampaignBehavior.InterruptedSnapshotExpiryAsHours + 1);

            Assert.Same(expired, Assert.Single(tracker.GetExpiredEncounters(now)));
        });
    }
}
