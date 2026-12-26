using GameInterface.Services.Time.Interfaces;
using Xunit;

namespace GameInterface.Tests.Services.Time;

public class MapTimeTrackerInterfaceTests
{
    private const int FramesPerHeartbeat = 5;
    private const long VanillaFrameTicks = 40L;
    private const long SlowFrameTicks = 10L;
    private const long FullSpeedHeartbeatTicks = FramesPerHeartbeat * VanillaFrameTicks;
    private const float FrameSeconds = 0.05f;

    [Fact]
    public void BeginCorrection_FirstHeartbeatRequestsHardSync()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.True(tracker.BeginCorrection(100L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(100L, serverTicks);
    }

    [Fact]
    public void GetTickCorrection_ClientWithinLeadBandKeepsVanillaFastForwardRate()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, GetPacedCorrection(tracker, 190L, VanillaFrameTicks));
    }

    [Fact]
    public void GetTickCorrection_SlowerServerDoesNotShrinkClientLeadBand()
    {
        var tracker = CreateSynchronizedTracker();

        RunHeartbeatFrames(tracker);

        tracker.BeginCorrection(125L, 1000L);
        Assert.Equal(0L, GetPacedCorrection(tracker, 190L, SlowFrameTicks));
    }

    [Fact]
    public void GetTickCorrection_HealthyFourHertzHeartbeatsDoNotPaceClient()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            long serverTicks = localTicks + 50L;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, vanillaDeltaTicks: SlowFrameTicks);
            Assert.Equal(serverTicks, localTicks);
        }
    }

    // At full speed a heartbeat covers 200 ticks, 5 frames of 40 ticks.
    // So one server runs at 50% and the other stalls every second heartbeat.
    [Theory]
    [InlineData(100L, 100L)]
    [InlineData(200L, 0L)]
    public void GetTickCorrection_SlowOrStallingServer_ClientSettlesAtServerSpeedWithoutPausing(
        long firstServerDelta,
        long secondServerDelta)
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;
        long serverTicks = 100L;

        void RunPair()
        {
            serverTicks += firstServerDelta;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, minimumFrameProgress: 1L);
            serverTicks += secondServerDelta;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, minimumFrameProgress: 1L);
        }

        for (int settlingPair = 0; settlingPair < 30; settlingPair++)
        {
            RunPair();
        }

        for (int checkedPair = 0; checkedPair < 30; checkedPair++)
        {
            long pairStartTicks = localTicks;
            RunPair();
            Assert.Equal(firstServerDelta + secondServerDelta, localTicks - pairStartTicks);
        }
    }

    [Fact]
    public void GetTickCorrection_ClientStopsWithServerAndFollowsWhenItMovesAgain()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;
        long serverTicks = 100L;

        // The server stands still long enough for the client to stop.
        for (int heartbeat = 0; heartbeat < 40; heartbeat++)
        {
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        long stoppedLocalTicks = localTicks;
        localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        Assert.Equal(stoppedLocalTicks, localTicks);

        // The server runs at full speed again.
        for (int heartbeat = 0; heartbeat < 2; heartbeat++)
        {
            serverTicks += FullSpeedHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        // The lead is now under the pause lead but still above the lead band, and the client already moves.
        Assert.True(localTicks > stoppedLocalTicks);

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            serverTicks += FullSpeedHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        // The client is back near 200 ticks per heartbeat.
        long resumedLocalTicks = localTicks;
        localTicks = RunHeartbeat(tracker, localTicks, serverTicks + FullSpeedHeartbeatTicks);
        Assert.InRange(localTicks - resumedLocalTicks, 190L, 210L);
    }

    [Theory]
    [InlineData(280L, 0L)]
    [InlineData(430L, -10L)]
    [InlineData(710L, -30L)]
    [InlineData(1000L, -40L)]
    public void GetTickCorrection_ClientSlowsInProportionToLeadUntilStop(long clientLeadTicks, long expectedCorrection)
    {
        // 40 ticks per 0.05 s frame is 800 per second, so the lead band is 280 ticks and the client stops at 840.
        // In between, every 14 ticks of lead above the band take one tick off the frame, rounded down.
        const long serverTicks = 300L;
        var tracker = CreateTrackerAtFullSpeed(serverTicks);

        Assert.Equal(expectedCorrection, GetPacedCorrection(tracker, serverTicks + clientLeadTicks, VanillaFrameTicks));
    }

    [Fact]
    public void GetTickCorrection_StoppedClientMovesAgainAsSoonAsLeadShrinks()
    {
        // The lead band is 280 ticks, so a lead of 2800 asks for 180 ticks off a frame that only has 40.
        const long serverTicks = 300L;
        var tracker = CreateTrackerAtFullSpeed(serverTicks);

        Assert.Equal(-40L, GetPacedCorrection(tracker, serverTicks + 2800L, VanillaFrameTicks));

        // The server moved on by 40 ticks in that frame. A lead of 430 takes 10 ticks off,
        // and nothing is left from the frame before.
        Assert.Equal(-10L, GetPacedCorrection(tracker, serverTicks + 40L + 430L, VanillaFrameTicks));
    }

    [Fact]
    public void GetTickCorrection_LongFrameKeepsStoppedClientStill()
    {
        // The client stands at the pause lead of 840 ticks when a one second frame adds 800.
        const long serverTicks = 300L;
        var tracker = CreateTrackerAtFullSpeed(serverTicks);

        Assert.Equal(-800L, GetPacedCorrection(tracker, serverTicks + 840L + 800L, 800L, 1f));
    }

    [Fact]
    public void GetTickCorrection_OneWayLatencyProjectsServerTimeForward()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.BeginCorrection(150L, 1000L, 0.2f);
        Assert.Equal(0L, GetPacedCorrection(tracker, 255L, SlowFrameTicks));
    }

    [Theory]
    [InlineData(150L, 2L)]
    [InlineData(600L, 10L)]
    public void GetTickCorrection_BehindClientCatchesUpInProportionUpToDoubleSpeed(
        long serverTicks,
        long expectedCorrection)
    {
        // 10 ticks per 0.05 s frame is 200 per second, so the lead band is 70 ticks.
        // A client 150 behind gets (150 - 70) / 1.5 * 0.05, rounded down to 2.
        // A client 600 behind would get 17, but a frame adds at most its own 10 ticks.
        var tracker = CreateTrackerWithServerRate();

        tracker.BeginCorrection(serverTicks, 1000L);
        Assert.Equal(expectedCorrection, GetPacedCorrection(tracker, 0L, SlowFrameTicks));
    }

    [Fact]
    public void GetTickCorrection_StaleHeartbeatStopsSimulation()
    {
        var tracker = CreateTrackerWithServerRate();

        tracker.AdvanceFrameClocks(10L, 0.8f);
        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.8f, 0d));
        tracker.AdvanceFrameClocks(10L, 0.8f);
        Assert.Equal(0L, tracker.GetTickCorrection(10L, 0.8f, 0d));
        tracker.AdvanceFrameClocks(10L, 0.8f);
        Assert.Equal(-10L, tracker.GetTickCorrection(10L, 0.8f, 0d));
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
        tracker.BeginCorrection(130L, 1000L);
        AssertJoinStatus(tracker, 130L, 10L, true, false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_ExcessivelyStaleHeartbeatRequestsRefreshImmediately()
    {
        var tracker = CreateJoinTracker(100L);
        RunHeartbeatFrames(tracker);
        tracker.BeginCorrection(1000L, 10000L);
        AssertJoinStatus(tracker, 100L, 10L, true, true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_FixedTransitDelayCatchesUpWithoutAnotherRefresh()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.AdvanceFrameClocks(10L, 0.1f);
        tracker.BeginCorrection(200L, 1000L);
        AssertJoinStatus(tracker, 110L, 10L, false, false);
        AssertJoinStatus(tracker, 200L, 10L, true, false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_PausedClientRequestsRefreshInsteadOfWaiting()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.AdvanceFrameClocks(10L, 0.1f);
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

    [Theory]
    [InlineData(209L, true)]
    [InlineData(211L, false)]
    public void CompleteCampaignJoinBaseline_ClientAheadUpToPauseLeadCompletesJoin(long clientLeadTicks, bool completes)
    {
        // 10 ticks per 0.05 s frame is 200 per second, so the lead band is 70 ticks and the pause lead is 210.
        const long serverTicks = 150L;
        var tracker = CreateJoinTracker(100L);
        RunHeartbeatFrames(tracker);

        tracker.BeginCorrection(serverTicks, 1000L);

        AssertJoinStatus(tracker, serverTicks + clientLeadTicks, 10L, completes, expectedRefresh: false);
    }

    [Fact]
    public void GetTickCorrection_BeforeFirstHeartbeatLeavesSimulationUnchanged()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.Equal(0L, GetPacedCorrection(tracker, 1000L, 10L, 1f));
    }

    [Fact]
    public void GetTickCorrection_PausedClientDoesNotCatchUpOrRunBackward()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, GetPacedCorrection(tracker, 0L, 0L, 1f));
        Assert.Equal(0L, GetPacedCorrection(tracker, 1000L, 0L, 1f));
    }

    [Fact]
    public void GetTickCorrection_LongFrameAloneDoesNotSlowClient()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, GetPacedCorrection(tracker, 250L, 100L, 1f));
    }

    private static long GetPacedCorrection(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long vanillaDeltaTicks,
        float realDt = FrameSeconds)
    {
        double correctionTicksPerSecond = tracker.GetCorrectionTicksPerSecond(localTicks, vanillaDeltaTicks);
        tracker.AdvanceFrameClocks(vanillaDeltaTicks, realDt);
        return tracker.GetTickCorrection(vanillaDeltaTicks, realDt, correctionTicksPerSecond);
    }

    private static void RunHeartbeatFrames(MapTimeTrackerInterface tracker)
    {
        for (int frame = 0; frame < FramesPerHeartbeat; frame++)
        {
            tracker.AdvanceFrameClocks(SlowFrameTicks, FrameSeconds);
        }
    }

    // Runs the frames between two heartbeats, then delivers the next one.
    private static long RunHeartbeat(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long serverTicks,
        long vanillaDeltaTicks = VanillaFrameTicks,
        long minimumFrameProgress = 0L)
    {
        for (int frame = 0; frame < FramesPerHeartbeat; frame++)
        {
            long frameStartTicks = localTicks;
            localTicks += vanillaDeltaTicks;
            localTicks += GetPacedCorrection(tracker, localTicks, vanillaDeltaTicks);
            Assert.True(localTicks - frameStartTicks >= minimumFrameProgress);
        }

        Assert.False(tracker.BeginCorrection(serverTicks, 1000L));
        return localTicks;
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

        RunHeartbeatFrames(tracker);

        tracker.BeginCorrection(150L, 1000L);
        return tracker;
    }

    // One heartbeat of 40 tick frames, so the client runs at 800 ticks per second.
    private static MapTimeTrackerInterface CreateTrackerAtFullSpeed(long serverTicks)
    {
        var tracker = CreateSynchronizedTracker();
        RunHeartbeat(tracker, 100L, serverTicks);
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
