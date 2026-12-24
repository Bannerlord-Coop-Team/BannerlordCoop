using GameInterface.Services.Time.Interfaces;
using System;
using Xunit;

namespace GameInterface.Tests.Services.Time;

public class MapTimeTrackerInterfaceTests
{
    [Fact]
    public void BeginCorrection_FirstHeartbeatRequestsHardSync()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.True(tracker.BeginCorrection(100L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(100L, serverTicks);
    }

    [Fact]
    public void PrepareCorrection_ClientWithinLeadBandKeepsVanillaFastForwardRate()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(190L, 40L);

        Assert.Equal(0L, tracker.GetTickCorrection(40L, 0.05f));
    }

    [Fact]
    public void PrepareCorrection_SlowerServerDoesNotShrinkClientLeadBand()
    {
        var tracker = CreateSynchronizedTracker();

        for (int frame = 0; frame < 5; frame++)
        {
            tracker.GetTickCorrection(10L, 0.05f);
        }

        tracker.BeginCorrection(125L, 1000L);
        tracker.PrepareCorrection(170L, 10L);

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Fact]
    public void PrepareCorrection_HealthyFourHertzHeartbeatsDoNotPaceClient()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            for (int frame = 0; frame < 5; frame++)
            {
                const long vanillaDeltaTicks = 10L;
                localTicks += vanillaDeltaTicks;
                tracker.PrepareCorrection(localTicks, vanillaDeltaTicks);
                localTicks += tracker.GetTickCorrection(vanillaDeltaTicks, 0.05f);
            }

            Assert.False(tracker.BeginCorrection(localTicks, 1000L));
        }
    }

    [Fact]
    public void PrepareCorrection_ClientAheadOfLeadBandSlowsWithoutPausing()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(250L, 10L);

        Assert.Equal(-2L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Fact]
    public void PrepareCorrection_ClientFarAheadStopsUntilServerCatchesUp()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(420L, 10L);
        Assert.Equal(-10L, tracker.GetTickCorrection(10L, 0.05f));

        Assert.Equal(-50L, tracker.GetTickCorrection(50L, 0.25f));
        tracker.BeginCorrection(220L, 1000L);
        tracker.PrepareCorrection(250L, 10L);

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Theory]
    [InlineData(210L, false)]
    [InlineData(230L, true)]
    public void PrepareCorrection_JoiningClientStaysPausedUntilResumeBandOrJoinEnds(long localTicks, bool joinEnds)
    {
        // At 200 ticks per second the lead band is 70 ticks. The pause starts above 210 and ends at 52.5.
        var tracker = CreateJoinTracker(100L);
        for (int frame = 0; frame < 5; frame++)
        {
            tracker.GetTickCorrection(10L, 0.05f);
        }

        tracker.BeginCorrection(150L, 1000L);
        tracker.PrepareCorrection(420L, 10L);
        Assert.Equal(-10L, tracker.GetTickCorrection(10L, 0.05f));
        tracker.PrepareCorrection(220L, 10L);
        Assert.Equal(-10L, tracker.GetTickCorrection(10L, 0.05f));

        if (joinEnds) tracker.EndCampaignJoinCatchUp();
        tracker.PrepareCorrection(localTicks, 10L);

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Theory]
    [InlineData(126L, 126L)]
    [InlineData(100L, 100L)]
    [InlineData(200L, 0L)]
    public void PrepareCorrection_SlowOrStallingServerNeverPausesClient(long firstServerDelta, long secondServerDelta)
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;
        long serverTicks = 100L;

        for (int heartbeat = 0; heartbeat < 120; heartbeat++)
        {
            serverTicks += heartbeat % 2 == 0 ? firstServerDelta : secondServerDelta;

            Assert.True(RunHeartbeat(tracker, ref localTicks, serverTicks) > 0L);
        }
    }

    [Fact]
    public void PrepareCorrection_ClientStopsWithServerAndFollowsWhenItMovesAgain()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;

        for (int heartbeat = 0; heartbeat < 40; heartbeat++)
        {
            RunHeartbeat(tracker, ref localTicks, 100L);
        }

        long stoppedLocalTicks = localTicks;
        RunHeartbeat(tracker, ref localTicks, 100L);

        Assert.Equal(stoppedLocalTicks, localTicks);

        RunHeartbeat(tracker, ref localTicks, 300L);
        RunHeartbeat(tracker, ref localTicks, 500L);

        Assert.True(localTicks > stoppedLocalTicks);
    }

    [Theory]
    [InlineData(280L, 0L)]
    [InlineData(420L, -10L)]
    [InlineData(700L, -30L)]
    [InlineData(850L, -40L)]
    public void PrepareCorrection_ClientSlowsInProportionToLeadUntilStop(long clientLeadTicks, long expectedCorrection)
    {
        // At 800 ticks per second the lead band is 280 ticks and the client stops at 840.
        const long serverTicks = 300L;
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;
        RunHeartbeat(tracker, ref localTicks, serverTicks);

        tracker.PrepareCorrection(serverTicks + clientLeadTicks, 40L);

        Assert.Equal(expectedCorrection, tracker.GetTickCorrection(40L, 0.05f));
    }

    [Theory]
    [InlineData(3L, true)]
    [InlineData(4L, false)]
    public void DeterminePacingState_BelowTenPercentSpeedCountsAsPaused(long correctedDeltaTicks, bool paused)
    {
        var expected = paused
            ? MapTimeTrackerInterface.CampaignTimePacingState.PausedForServer
            : MapTimeTrackerInterface.CampaignTimePacingState.Slowing;

        Assert.Equal(expected, MapTimeTrackerInterface.DeterminePacingState(40L, correctedDeltaTicks, heartbeatStale: false));
    }

    [Fact]
    public void PrepareCorrection_OneWayLatencyProjectsServerTimeForward()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.BeginCorrection(150L, 1000L, 0.075f);
        tracker.PrepareCorrection(230L, 10L);

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Fact]
    public void PrepareCorrection_BehindClientNeverExceedsDoubleSpeed()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(0L, 10L);

        Assert.Equal(2L, tracker.GetTickCorrection(10L, 0.05f));
    }

    [Fact]
    public void GetTickCorrection_StaleHeartbeatStopsSimulation()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.8f));
        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.8f));
        Assert.Equal(-10L, tracker.GetTickCorrection(10L, 0.8f));
    }

    [Fact]
    public void BeginCorrection_LargeServerJumpRequestsHardSync()
    {
        var tracker = CreateSynchronizedTracker();

        Assert.True(tracker.BeginCorrection(1000L, 100L));
    }

    [Fact]
    public void BeginCorrection_QueuedHeartbeatPreservesPendingHardSyncAndUsesLatestTicks()
    {
        var tracker = new MapTimeTrackerInterface();
        tracker.BeginCorrection(100L, 1000L);

        Assert.True(tracker.BeginCorrection(110L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(110L, serverTicks);
    }

    [Fact]
    public void BeginCorrection_QueuedHeartbeatPreservesPendingDiscontinuity()
    {
        var tracker = CreateSynchronizedTracker();
        tracker.BeginCorrection(1000L, 100L);

        Assert.True(tracker.BeginCorrection(1010L, 100L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(1010L, serverTicks);
    }

    [Fact]
    public void ResetForCampaignJoin_ClearsPreviousServerSample()
    {
        var tracker = CreateSynchronizedTracker();
        Assert.False(tracker.BeginCorrection(110L, 1000L));
        tracker.ResetForCampaignJoin();
        Assert.True(tracker.BeginCorrection(120L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(120L, serverTicks);
    }

    [Fact]
    public void ResetForCampaignJoin_DropsHeartbeatsUntilJoinBaseline()
    {
        var tracker = CreateSynchronizedTracker();
        tracker.ResetForCampaignJoin();
        tracker.SyncCampaignTime(120L, 0f);
        Assert.False(tracker.TryConsumeHardSync(out _));
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_WaitsForPostBaselineHeartbeatBeforeCompletingJoin()
    {
        var tracker = CreateJoinTracker(120L);
        AssertJoinStatus(tracker, 120L, 10L, false, false);
        tracker.BeginCorrection(120L, 1000L);
        AssertJoinStatus(tracker, 120L, 10L, true, false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_ExcessivelyStaleHeartbeatRequestsRefreshImmediately()
    {
        var tracker = CreateJoinTracker(100L);
        for (int frame = 0; frame < 5; frame++)
        {
            tracker.GetTickCorrection(10L, 0.05f);
        }
        tracker.BeginCorrection(1000L, 10000L);
        AssertJoinStatus(tracker, 100L, 10L, true, true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_FixedTransitDelayCatchesUpWithoutAnotherRefresh()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.GetTickCorrection(10L, 0.1f);
        tracker.BeginCorrection(200L, 1000L);
        AssertJoinStatus(tracker, 110L, 10L, false, false);
        AssertJoinStatus(tracker, 200L, 10L, true, false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_PausedClientRequestsRefreshInsteadOfWaiting()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.GetTickCorrection(10L, 0.1f);
        tracker.BeginCorrection(200L, 1000L);
        AssertJoinStatus(tracker, 110L, 0L, false, false);
        tracker.BeginCorrection(200L, 1000L);
        AssertJoinStatus(tracker, 110L, 0L, true, true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_IgnoresHeartbeatOlderThanBaseline()
    {
        var tracker = CreateJoinTracker(200L);
        Assert.False(tracker.BeginCorrection(190L, 1000L));
        AssertJoinStatus(tracker, 200L, 10L, false, false);
        Assert.False(tracker.TryConsumeHardSync(out _));

        Assert.False(tracker.BeginCorrection(210L, 1000L));
        AssertJoinStatus(tracker, 210L, 10L, true, false);
        Assert.False(tracker.TryConsumeHardSync(out _));
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_NormalCorrectionResumesAfterCurrentHeartbeat()
    {
        var tracker = CreateJoinTracker(200L);
        Assert.False(tracker.BeginCorrection(210L, 100L));
        Assert.False(tracker.TryConsumeHardSync(out _));
        AssertJoinStatus(tracker, 210L, 10L, true, false);

        Assert.True(tracker.BeginCorrection(1000L, 100L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(1000L, serverTicks);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_ForwardDiscontinuityRequestsRefreshWithoutHardSync()
    {
        var tracker = CreateJoinTracker(100L);
        Assert.False(tracker.BeginCorrection(2000L, 100L));
        Assert.False(tracker.TryConsumeHardSync(out _));
        AssertJoinStatus(tracker, 100L, 10L, true, true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_LateFirstHeartbeatFromSlowServerStillCompletesJoin()
    {
        var tracker = CreateJoinTracker(100L);
        long localTicks = 100L;
        long serverTicks = 100L;

        // The first three heartbeats never arrive.
        for (int frame = 0; frame < 15; frame++)
        {
            localTicks += 40L + tracker.GetTickCorrection(40L, 0.05f);
        }
        serverTicks += 300L;

        bool completed = false;
        for (int heartbeat = 0; heartbeat < 40 && !completed; heartbeat++)
        {
            serverTicks += 100L;
            RunHeartbeat(tracker, ref localTicks, serverTicks);
            completed = tracker.TryCompleteCampaignJoinCatchUp(localTicks, 40L, out bool refreshRequired);
            Assert.False(refreshRequired);
        }

        Assert.True(completed);
    }

    [Fact]
    public void EndCampaignJoinCatchUp_IgnoresOlderHeartbeatsThenLiftsJoinSlowdownLimit()
    {
        const float frameSeconds = 0.0625f;
        var tracker = CreateJoinTracker(100L);
        Assert.False(tracker.BeginCorrection(80L, 1000L));
        tracker.EndCampaignJoinCatchUp();
        Assert.False(tracker.BeginCorrection(90L, 1000L));
        Assert.False(tracker.BeginCorrection(100L, 1000L));

        for (int frame = 0; frame < 5; frame++)
        {
            tracker.GetTickCorrection(40L, frameSeconds);
        }

        Assert.False(tracker.BeginCorrection(200L, 1000L));
        tracker.PrepareCorrection(840L, 40L);
        Assert.Equal(-37L, tracker.GetTickCorrection(40L, frameSeconds));

        Assert.True(tracker.BeginCorrection(150L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long hardSyncTicks));
        Assert.Equal(150L, hardSyncTicks);
    }

    [Fact]
    public void GetTickCorrection_BeforeFirstHeartbeatLeavesSimulationUnchanged()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.Equal(0L, tracker.GetTickCorrection(10L, 1f));
    }

    [Fact]
    public void GetTickCorrection_PausedClientDoesNotCatchUpOrRunBackward()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(100L, 0L);

        Assert.Equal(0L, tracker.GetTickCorrection(0L, 1f));
        Assert.Equal(0L, tracker.GetTickCorrection(0L, 1f));
    }

    [Fact]
    public void PrepareCorrection_PostHitchVanillaProgressIsNotAppliedTwice()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.PrepareCorrection(150L, 100L);

        Assert.Equal(0L, tracker.GetTickCorrection(100L, 1f));
    }

    // Runs five 40 tick frames, then delivers a heartbeat. Returns the fewest ticks a frame applied, at most 40.
    private static long RunHeartbeat(MapTimeTrackerInterface tracker, ref long localTicks, long serverTicks)
    {
        const long vanillaDeltaTicks = 40L;
        long slowestDeltaTicks = vanillaDeltaTicks;

        for (int frame = 0; frame < 5; frame++)
        {
            localTicks += vanillaDeltaTicks;
            tracker.PrepareCorrection(localTicks, vanillaDeltaTicks);
            long correctionTicks = tracker.GetTickCorrection(vanillaDeltaTicks, 0.05f);
            localTicks += correctionTicks;
            slowestDeltaTicks = Math.Min(slowestDeltaTicks, vanillaDeltaTicks + correctionTicks);
        }

        Assert.False(tracker.BeginCorrection(serverTicks, 1000L));
        return slowestDeltaTicks;
    }

    private static MapTimeTrackerInterface CreateSynchronizedTracker()
    {
        var tracker = new MapTimeTrackerInterface();
        tracker.BeginCorrection(100L, 1000L);
        tracker.TryConsumeHardSync(out _);
        return tracker;
    }

    private static MapTimeTrackerInterface CreateTrackerWithServerRate()
    {
        var tracker = CreateSynchronizedTracker();

        for (int frame = 0; frame < 5; frame++)
        {
            tracker.GetTickCorrection(10L, 0.05f);
        }

        tracker.BeginCorrection(150L, 1000L);
        return tracker;
    }

    private static MapTimeTrackerInterface CreateJoinTracker(long baselineTicks)
    {
        var tracker = CreateSynchronizedTracker();
        tracker.ResetForCampaignJoin();
        tracker.CompleteCampaignJoinBaseline(baselineTicks);
        return tracker;
    }

    private static void AssertJoinStatus(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long localDeltaTicks,
        bool expectedComplete,
        bool expectedRefresh)
    {
        Assert.Equal(expectedComplete,
            tracker.TryCompleteCampaignJoinCatchUp(localTicks, localDeltaTicks, out bool refreshRequired));
        Assert.Equal(expectedRefresh, refreshRequired);
    }
}
