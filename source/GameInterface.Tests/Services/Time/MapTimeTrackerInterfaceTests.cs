using Common.Util;
using GameInterface.Services.Time.Interfaces;
using TaleWorlds.CampaignSystem;
using Xunit;

namespace GameInterface.Tests.Services.Time;

public class MapTimeTrackerInterfaceTests
{
    private const int FramesPerHeartbeat = 5;
    private const float FrameSeconds = 0.05f;

    // Normal speed is 200 ticks per second, fast forward 800. The lead band is 0.35 s of that and the pause lead 1.05 s.
    private const long NormalSpeedFrameTicks = 10L;
    private const long NormalSpeedLeadBandTicks = 70L;
    private const long NormalSpeedPauseLeadTicks = 210L;
    private const long FastForwardFrameTicks = 40L;
    private const long FastForwardHeartbeatTicks = FramesPerHeartbeat * FastForwardFrameTicks;
    private const long FastForwardLeadBandTicks = 280L;
    private const long FastForwardPauseLeadTicks = 840L;

    [Fact]
    public void BeginCorrection_FirstHeartbeatRequestsHardSync()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.True(tracker.BeginCorrection(100L, 1000L));
        Assert.True(tracker.TryConsumeHardSync(out long serverTicks));
        Assert.Equal(100L, serverTicks);
    }

    [Fact]
    public void PaceFrame_ClientWithinLeadBandKeepsVanillaFastForwardRate()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, tracker.PaceFrame(190L, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_SlowerServerDoesNotShrinkClientLeadBand()
    {
        // The server runs at half the client's speed. A band of its speed would be 35 ticks, less than this lead.
        const long serverTicks = 125L;
        var tracker = CreateTrackerWithServerRate(serverTicks);

        Assert.Equal(0L, tracker.PaceFrame(
            serverTicks + NormalSpeedLeadBandTicks - 5L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_HealthyFourHertzHeartbeatsDoNotPaceClient()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = 100L;

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            long serverTicks = localTicks + 50L;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, vanillaDeltaTicks: NormalSpeedFrameTicks);
            Assert.Equal(serverTicks, localTicks);
        }
    }

    // A fast forward heartbeat covers 200 ticks, so one server runs at 50% and the other stalls every second heartbeat.
    [Theory]
    [InlineData(100L, 100L)]
    [InlineData(200L, 0L)]
    public void PaceFrame_SlowOrStallingServer_ClientSettlesAtServerSpeedWithoutPausing(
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
    public void PaceFrame_ClientStopsWithServer()
    {
        const long serverTicks = 100L;
        var tracker = CreateSynchronizedTracker();
        long stoppedLocalTicks = RunUntilClientStops(tracker, serverTicks);

        Assert.Equal(stoppedLocalTicks, RunHeartbeat(tracker, stoppedLocalTicks, serverTicks));
    }

    [Fact]
    public void PaceFrame_StoppedClientFollowsServerBackToFastForward()
    {
        long serverTicks = 100L;
        var tracker = CreateSynchronizedTracker();
        long stoppedLocalTicks = RunUntilClientStops(tracker, serverTicks);
        long localTicks = stoppedLocalTicks;

        for (int heartbeat = 0; heartbeat < 2; heartbeat++)
        {
            serverTicks += FastForwardHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        // The lead is now under the pause lead but still above the lead band, and the client already moves.
        Assert.True(localTicks > stoppedLocalTicks);

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            serverTicks += FastForwardHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        // The client is back near 200 ticks per heartbeat.
        long resumedLocalTicks = localTicks;
        localTicks = RunHeartbeat(tracker, localTicks, serverTicks + FastForwardHeartbeatTicks);
        Assert.InRange(localTicks - resumedLocalTicks, 190L, 210L);
    }

    [Theory]
    [InlineData(FastForwardLeadBandTicks, 0L)]
    [InlineData(430L, -10L)]
    [InlineData(710L, -30L)]
    [InlineData(1000L, -40L)]
    public void PaceFrame_ClientSlowsInProportionToLeadUntilStop(long clientLeadTicks, long expectedCorrection)
    {
        // Between the lead band and the pause lead, every 14 ticks of lead take one tick off the frame, rounded down.
        const long serverTicks = 300L;
        var tracker = CreateTrackerWithServerRate(serverTicks, FastForwardFrameTicks);

        Assert.Equal(expectedCorrection, tracker.PaceFrame(
            serverTicks + clientLeadTicks, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_StoppedClientMovesAgainAsSoonAsLeadShrinks()
    {
        const long serverTicks = 300L;
        const long localTicks = serverTicks + FastForwardPauseLeadTicks + 30L;
        var tracker = CreateTrackerWithServerRate(serverTicks, FastForwardFrameTicks);

        // This lead asks for 42 ticks off a frame that only has 40, so the client stands still.
        Assert.Equal(-FastForwardFrameTicks, tracker.PaceFrame(localTicks, FastForwardFrameTicks, FrameSeconds));

        // The next frame starts from the same place while the server moved on by 40 ticks, so the lead is 830.
        // That takes 39 ticks off, and nothing is left from the frame before.
        Assert.Equal(-39L, tracker.PaceFrame(localTicks, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_LongFrameKeepsStoppedClientStill()
    {
        // The client stands at the pause lead when a one second frame adds 800 ticks.
        const long serverTicks = 300L;
        var tracker = CreateTrackerWithServerRate(serverTicks, FastForwardFrameTicks);

        Assert.Equal(-800L, tracker.PaceFrame(serverTicks + FastForwardPauseLeadTicks + 800L, 800L, 1f));
    }

    // The other pacing tests call PaceFrame, so only this one sees its result reach the campaign's clock.
    [Fact]
    public void ApplyClientSimulationTime_ClientAheadSlowsCampaignClock()
    {
        const long serverTicks = 300L;
        var mapTimeTracker = new MapTimeTracker
        {
            _numTicks = serverTicks + 430L,
            _deltaTimeInTicks = FastForwardFrameTicks,
        };
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.MapTimeTracker = mapTimeTracker;
        var tracker = CreateTrackerWithServerRate(serverTicks, FastForwardFrameTicks);

        tracker.ApplyClientSimulationTime(campaign, FrameSeconds);

        Assert.Equal(serverTicks + 420L, mapTimeTracker._numTicks);
        Assert.Equal(30L, mapTimeTracker._deltaTimeInTicks);
    }

    [Fact]
    public void PaceFrame_OneWayLatencyProjectsServerTimeForward()
    {
        // In 0.2 s the server moves on from 150 to 190, so this lead is just inside the band.
        // Without the latency it would be 105 ticks.
        var tracker = CreateTrackerWithServerRate();

        tracker.BeginCorrection(150L, 1000L, 0.2f);
        Assert.Equal(0L, tracker.PaceFrame(
            190L + NormalSpeedLeadBandTicks - 5L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Theory]
    [InlineData(150L, 2L)]
    [InlineData(600L, 10L)]
    public void PaceFrame_BehindClientCatchesUpInProportionUpToDoubleSpeed(
        long serverTicks,
        long expectedCorrection)
    {
        // A client 150 behind is 80 past the lead band and gets 80 / 1.5 * 0.05, rounded down to 2.
        // A client 600 behind would get 17, but a frame adds at most its own 10 ticks.
        var tracker = CreateTrackerWithServerRate();

        tracker.BeginCorrection(serverTicks, 1000L);
        Assert.Equal(expectedCorrection, tracker.PaceFrame(0L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_StaleHeartbeatStopsSimulation()
    {
        // The client moves with the server, 160 ticks per 0.8 s frame, so only the heartbeat timeout can stop it.
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, tracker.PaceFrame(310L, 160L, 0.8f));
        Assert.Equal(0L, tracker.PaceFrame(470L, 160L, 0.8f));
        Assert.Equal(-160L, tracker.PaceFrame(630L, 160L, 0.8f));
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
        RunHeartbeat(tracker, 100L, 1000L, NormalSpeedFrameTicks);
        AssertJoinStatus(tracker, 100L, 10L, true, true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_FixedTransitDelayCatchesUpWithoutAnotherRefresh()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.PaceFrame(110L, 10L, 0.1f);
        tracker.BeginCorrection(200L, 1000L);
        AssertJoinStatus(tracker, 110L, 10L, false, false);
        AssertJoinStatus(tracker, 200L, 10L, true, false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_PausedClientRequestsRefreshInsteadOfWaiting()
    {
        var tracker = CreateJoinTracker(100L);
        tracker.PaceFrame(110L, 10L, 0.1f);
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
    [InlineData(NormalSpeedPauseLeadTicks - 1L, true)]
    [InlineData(NormalSpeedPauseLeadTicks + 1L, false)]
    public void CompleteCampaignJoinBaseline_ClientAheadUpToPauseLeadCompletesJoin(long clientLeadTicks, bool completes)
    {
        const long serverTicks = 150L;
        var tracker = CreateJoinTracker(100L);
        RunHeartbeat(tracker, 100L, serverTicks, NormalSpeedFrameTicks);

        AssertJoinStatus(tracker, serverTicks + clientLeadTicks, 10L, completes, expectedRefresh: false);
    }

    [Fact]
    public void PaceFrame_BeforeFirstHeartbeatLeavesSimulationUnchanged()
    {
        var tracker = new MapTimeTrackerInterface();

        Assert.Equal(0L, tracker.PaceFrame(1000L, 10L, 1f));
    }

    [Fact]
    public void PaceFrame_PausedClientDoesNotCatchUpOrRunBackward()
    {
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, tracker.PaceFrame(0L, 0L, 1f));
        Assert.Equal(0L, tracker.PaceFrame(1000L, 0L, 1f));
    }

    [Fact]
    public void PaceFrame_LongFrameAloneDoesNotSlowClient()
    {
        // The server is at 150, so the whole lead of 100 ticks is this one frame.
        var tracker = CreateTrackerWithServerRate();

        Assert.Equal(0L, tracker.PaceFrame(250L, 100L, 1f));
    }

    // Runs the frames between two heartbeats, then delivers the next one.
    private static long RunHeartbeat(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long serverTicks,
        long vanillaDeltaTicks = FastForwardFrameTicks,
        long minimumFrameProgress = 0L)
    {
        for (int frame = 0; frame < FramesPerHeartbeat; frame++)
        {
            long frameStartTicks = localTicks;
            localTicks += vanillaDeltaTicks;
            localTicks += tracker.PaceFrame(localTicks, vanillaDeltaTicks, FrameSeconds);
            Assert.InRange(localTicks - frameStartTicks, minimumFrameProgress, long.MaxValue);
        }

        Assert.False(tracker.BeginCorrection(serverTicks, 1000L));
        return localTicks;
    }

    // Fast forwards next to a server that stands still, for long enough that the client has stopped.
    private static long RunUntilClientStops(MapTimeTrackerInterface tracker, long serverTicks)
    {
        long localTicks = serverTicks;
        for (int heartbeat = 0; heartbeat < 40; heartbeat++)
        {
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks);
        }

        return localTicks;
    }

    private static MapTimeTrackerInterface CreateSynchronizedTracker()
    {
        var tracker = new MapTimeTrackerInterface();
        tracker.BeginCorrection(100L, 1000L);
        tracker.TryConsumeHardSync(out _);
        return tracker;
    }

    // One heartbeat after the start at 100, so both speeds are known.
    private static MapTimeTrackerInterface CreateTrackerWithServerRate(
        long serverTicks = 150L,
        long frameTicks = NormalSpeedFrameTicks)
    {
        var tracker = CreateSynchronizedTracker();
        RunHeartbeat(tracker, 100L, serverTicks, frameTicks);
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
