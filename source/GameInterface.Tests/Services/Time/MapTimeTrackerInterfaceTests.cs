using Common.Util;
using GameInterface.Services.Time.Interfaces;
using GameInterface.Tests.Services.SiegeEvents;
using TaleWorlds.CampaignSystem;
using Xunit;

namespace GameInterface.Tests.Services.Time;

// One test sets the static CampaignTime.TimeTicksPerSecond, so this class can't run beside others.
[Collection(nameof(CampaignCurrentCollection))]
public class MapTimeTrackerInterfaceTests
{
    private const int FramesPerHeartbeat = 5;
    private const float FrameSeconds = 0.05f;
    private const long StartTicks = 100L;

    // Normal speed is 200 ticks per second, fast forward 800. The lead band is 0.35 s of that and the pause lead 1.05 s.
    private const long NormalSpeedFrameTicks = 10L;
    private const long NormalSpeedHeartbeatTicks = FramesPerHeartbeat * NormalSpeedFrameTicks;
    private const long NormalSpeedServerTicks = StartTicks + NormalSpeedHeartbeatTicks;
    private const long NormalSpeedLeadBandTicks = 70L;
    private const long NormalSpeedPauseLeadTicks = 210L;
    private const long FastForwardFrameTicks = 40L;
    private const long FastForwardHeartbeatTicks = FramesPerHeartbeat * FastForwardFrameTicks;
    private const long FastForwardServerTicks = StartTicks + FastForwardHeartbeatTicks;
    private const long FastForwardLeadBandTicks = 280L;
    private const long FastForwardPauseLeadTicks = 840L;

    // The server progress in one heartbeat above which a hard sync is requested.
    private const long MaxServerProgressTicks = 1000L;

    // The values of CreateJoinTrackerBehindServer.
    private const long JoinFrameTicks = 10L;
    private const long JoinLocalTicks = StartTicks + JoinFrameTicks;
    private const long JoinServerTicks = StartTicks + 100L;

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
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        // 60 ticks are more than this frame, but still inside the lead band of normal speed.
        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + 60L, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_FirstFastForwardFrameUsesLeadBandOfNormalSpeed()
    {
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        // 110 ticks are past the lead band of normal speed (70), but inside the one of fast forward (280).
        Assert.Equal(-2L, tracker.PaceFrame(NormalSpeedServerTicks + 110L, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_SecondFrameAfterSpeedChangeUsesNewLeadBand()
    {
        // The client goes from fast forward back to normal speed.
        var tracker = CreateTrackerWithKnownRates(FastForwardServerTicks, FastForwardFrameTicks);
        Assert.Equal(0L, tracker.PaceFrame(FastForwardServerTicks + 140L, NormalSpeedFrameTicks, FrameSeconds));

        // The server moved on by 40 ticks, so the lead is 110. That is past the new lead band of 70, but inside the old
        // one of 280.
        Assert.Equal(-2L, tracker.PaceFrame(FastForwardServerTicks + 150L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_SpeedChangeBeforeServerSpeedIsKnownKeepsProjection()
    {
        // Without a second heartbeat the server is taken to be as fast as the client was, 200 ticks per second. In the
        // 0.8 s before the last frame it gets from 100 to 260. At the new speed it would get to 740. The client is at
        // 150, so 110 behind, 40 past the lead band, and gets 40 / 1.5 * 0.05, rounded down to 1.
        var tracker = CreateJoinTracker(StartTicks);
        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 10L, NormalSpeedFrameTicks, FrameSeconds));
        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 10L, 0L, 0.75f));
        Assert.Equal(1L, tracker.PaceFrame(StartTicks + 50L, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_SlowerServerDoesNotShrinkClientLeadBand()
    {
        // The server runs at half the client's speed. A band of its speed would be 35 ticks, less than this lead.
        const long serverTicks = StartTicks + (NormalSpeedHeartbeatTicks / 2L);
        var tracker = CreateTrackerWithKnownRates(serverTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(
            serverTicks + NormalSpeedLeadBandTicks - 5L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_HealthyFourHertzHeartbeatsDoNotPaceClient()
    {
        var tracker = CreateSynchronizedTracker();
        long localTicks = StartTicks;

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            long serverTicks = localTicks + NormalSpeedHeartbeatTicks;
            localTicks = RunHeartbeat(
                tracker, localTicks, serverTicks, NormalSpeedFrameTicks, minimumFrameProgress: NormalSpeedFrameTicks);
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
        long localTicks = StartTicks;
        long serverTicks = StartTicks;

        // minimumFrameProgress: 1L fails the test on any stopped frame.
        void RunPair()
        {
            serverTicks += firstServerDelta;
            localTicks = RunHeartbeat(
                tracker, localTicks, serverTicks, FastForwardFrameTicks, minimumFrameProgress: 1L);
            serverTicks += secondServerDelta;
            localTicks = RunHeartbeat(
                tracker, localTicks, serverTicks, FastForwardFrameTicks, minimumFrameProgress: 1L);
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
    public void PaceFrame_StoppedClientFollowsServerBackToFastForward()
    {
        long serverTicks = StartTicks;
        var tracker = CreateSynchronizedTracker();

        // Fast forwards next to a server that stands still, for long enough that the client has stopped.
        long stoppedLocalTicks = serverTicks;
        for (int heartbeat = 0; heartbeat < 40; heartbeat++)
        {
            stoppedLocalTicks = RunHeartbeat(tracker, stoppedLocalTicks, serverTicks, FastForwardFrameTicks);
        }

        // The lead already includes the frame it stops, so the client rests up to one frame under the pause lead.
        Assert.InRange(
            stoppedLocalTicks - serverTicks,
            FastForwardPauseLeadTicks - FastForwardFrameTicks,
            FastForwardPauseLeadTicks);

        long localTicks = RunHeartbeat(tracker, stoppedLocalTicks, serverTicks, FastForwardFrameTicks);
        Assert.Equal(stoppedLocalTicks, localTicks);

        for (int heartbeat = 0; heartbeat < 2; heartbeat++)
        {
            serverTicks += FastForwardHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, FastForwardFrameTicks);
        }

        // The lead is now under the pause lead but still above the lead band, and the client already moves.
        Assert.True(localTicks > stoppedLocalTicks);

        for (int heartbeat = 0; heartbeat < 8; heartbeat++)
        {
            serverTicks += FastForwardHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, FastForwardFrameTicks);
        }

        // The client is back near 200 ticks per heartbeat.
        long resumedLocalTicks = localTicks;
        localTicks = RunHeartbeat(
            tracker, localTicks, serverTicks + FastForwardHeartbeatTicks, FastForwardFrameTicks);
        Assert.InRange(localTicks - resumedLocalTicks, 190L, 210L);
    }

    [Theory]
    [InlineData(FastForwardLeadBandTicks, 0L)]
    [InlineData(FastForwardLeadBandTicks + 150L, -10L)]
    [InlineData(FastForwardLeadBandTicks + 430L, -30L)]
    [InlineData(FastForwardPauseLeadTicks + 160L, -40L)]
    public void PaceFrame_ClientSlowsInProportionToLeadUntilStop(long clientLeadTicks, long expectedCorrection)
    {
        // Between the lead band and the pause lead, every 14 ticks of lead take one tick off the frame, rounded down.
        var tracker = CreateTrackerWithKnownRates(FastForwardServerTicks, FastForwardFrameTicks);

        Assert.Equal(expectedCorrection, tracker.PaceFrame(
            FastForwardServerTicks + clientLeadTicks, FastForwardFrameTicks, FrameSeconds));
    }

    // In 32 frames, 1 tick past the lead band takes 32 * 1 / 0.7 * 0.05 = 2.3 ticks off a client ahead of the server.
    // Behind the server it adds 32 * 1 / 1.5 * 0.05 = 1.07, and 31 ticks past it add 33.07. All round toward zero.
    [Theory]
    [InlineData(NormalSpeedLeadBandTicks + 1L, -2L)]
    [InlineData(-NormalSpeedLeadBandTicks - 1L, 1L)]
    [InlineData(-NormalSpeedLeadBandTicks - 31L, 33L)]
    public void PaceFrame_CorrectionsSmallerThanOneTickAddUp(long clientLeadTicks, long expectedCorrection)
    {
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);
        long serverTicks = NormalSpeedServerTicks;
        long totalCorrection = 0L;

        for (int frame = 0; frame < 32; frame++)
        {
            // Keeps the heartbeat from getting too old.
            if (frame == 16) tracker.BeginCorrection(serverTicks, MaxServerProgressTicks);

            totalCorrection += tracker.PaceFrame(serverTicks + clientLeadTicks, NormalSpeedFrameTicks, FrameSeconds);
            serverTicks += NormalSpeedFrameTicks;
        }

        Assert.Equal(expectedCorrection, totalCorrection);
    }

    [Fact]
    public void PaceFrame_StoppedClientMovesAgainAsSoonAsLeadShrinks()
    {
        const long localTicks = FastForwardServerTicks + FastForwardPauseLeadTicks + 30L;
        var tracker = CreateTrackerWithKnownRates(FastForwardServerTicks, FastForwardFrameTicks);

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
        var tracker = CreateTrackerWithKnownRates(FastForwardServerTicks, FastForwardFrameTicks);

        Assert.Equal(-800L, tracker.PaceFrame(FastForwardServerTicks + FastForwardPauseLeadTicks + 800L, 800L, 1f));
    }

    // The other pacing tests call PaceFrame, so only this one sees its result reach the campaign's clock.
    [Fact]
    public void ApplyClientSimulationTime_ClientAheadSlowsCampaignClock()
    {
        // A lead of 150 ticks past the lead band takes 10 of the frame's 40 ticks off.
        var campaignClock = new MapTimeTracker
        {
            _numTicks = FastForwardServerTicks + FastForwardLeadBandTicks + 150L,
            _deltaTimeInTicks = FastForwardFrameTicks,
        };
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.MapTimeTracker = campaignClock;
        var tracker = CreateTrackerWithKnownRates(FastForwardServerTicks, FastForwardFrameTicks);
        long originalTicksPerSecond = CampaignTime.TimeTicksPerSecond;

        try
        {
            CampaignTime.TimeTicksPerSecond = 1000L;
            tracker.ApplyClientSimulationTime(campaign, FrameSeconds);
        }
        finally
        {
            CampaignTime.TimeTicksPerSecond = originalTicksPerSecond;
        }

        Assert.Equal(FastForwardServerTicks + FastForwardLeadBandTicks + 140L, campaignClock._numTicks);
        Assert.Equal(30L, campaignClock._deltaTimeInTicks);
        // The campaign's frame delta counts in units of 4320 map seconds, here of 1000 ticks each.
        Assert.Equal(30f, campaign.CampaignDt * 4320f * 1000f, 3);
    }

    [Fact]
    public void PaceFrame_OneWayLatencyProjectsServerTimeForward()
    {
        // In 0.2 s the server moves on by 40 ticks, so this lead is just inside the band.
        // Without the latency it would be 105 ticks.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        tracker.BeginCorrection(NormalSpeedServerTicks, MaxServerProgressTicks, 0.2f);
        Assert.Equal(0L, tracker.PaceFrame(
            NormalSpeedServerTicks + 40L + NormalSpeedLeadBandTicks - 5L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Theory]
    [InlineData(150L, 2L)]
    [InlineData(600L, 10L)]
    public void PaceFrame_BehindClientCatchesUpInProportionUpToDoubleSpeed(
        long clientLagTicks,
        long expectedCorrection)
    {
        // The client is at 0, so the server's time is its lag.
        // A client 150 behind is 80 past the lead band and gets 80 / 1.5 * 0.05, rounded down to 2.
        // A client 600 behind would get 17, but a frame adds at most its own 10 ticks.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        tracker.BeginCorrection(clientLagTicks, MaxServerProgressTicks);
        Assert.Equal(expectedCorrection, tracker.PaceFrame(0L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_StaleHeartbeatStopsSimulation()
    {
        // The client moves with the server, 160 ticks per 0.8 s frame, so only the heartbeat timeout can stop it.
        // The first frame after a heartbeat doesn't count toward its age, so the age is 0, 0.8 and then 1.6 s, past the
        // 1.25 s timeout.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + 160L, 160L, 0.8f));
        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + 320L, 160L, 0.8f));
        Assert.Equal(-160L, tracker.PaceFrame(NormalSpeedServerTicks + 480L, 160L, 0.8f));
    }

    [Fact]
    public void PaceFrame_SpeedIsMeasuredWhileHeartbeatIsStale()
    {
        // The client is 50 ticks ahead of a server that stands still. The first frame after a heartbeat doesn't count
        // toward its age, so the heartbeat is 1.5 s old when the client starts to fast forward.
        const long localTicks = StartTicks + 50L;
        var tracker = CreateTrackerWithKnownRates(StartTicks, NormalSpeedFrameTicks);
        tracker.PaceFrame(localTicks, 0L, 1f);
        tracker.PaceFrame(localTicks, 0L, 1.5f);
        Assert.Equal(-FastForwardFrameTicks, tracker.PaceFrame(
            localTicks + FastForwardFrameTicks, FastForwardFrameTicks, FrameSeconds));

        // That frame was taken off whole, so the same one runs again after the next heartbeat. The lead is then 90, the
        // 50 plus this frame's 40. That is past the lead band of normal speed (70), but inside the one of fast forward
        // (280).
        tracker.BeginCorrection(StartTicks, MaxServerProgressTicks);
        Assert.Equal(0L, tracker.PaceFrame(
            localTicks + FastForwardFrameTicks, FastForwardFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_FrameWithoutTimeDoesNotAgeHeartbeat()
    {
        // The first frame after a heartbeat doesn't count toward its age. A frame without time isn't that frame yet, or
        // the last one here would find the heartbeat 1.6 s old.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks, 0L, 0f));
        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + 160L, 160L, 0.8f));
        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + 320L, 160L, 0.8f));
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
    public void CompleteCampaignJoinBaseline_ClientFarBehindRequestsRefreshImmediately()
    {
        // More than the 2 s (400 ticks) a join may be behind, but under the hard sync limit.
        const long serverTicks = StartTicks + 900L;
        var tracker = CreateJoinTracker(StartTicks);
        long localTicks = RunHeartbeat(tracker, StartTicks, serverTicks, NormalSpeedFrameTicks);
        AssertJoinStatus(tracker, localTicks, NormalSpeedFrameTicks, expectedComplete: true, expectedRefresh: true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_FixedTransitDelayCatchesUpWithoutAnotherRefresh()
    {
        var tracker = CreateJoinTrackerBehindServer();
        AssertJoinStatus(tracker, JoinLocalTicks, JoinFrameTicks, expectedComplete: false, expectedRefresh: false);
        AssertJoinStatus(tracker, JoinServerTicks, JoinFrameTicks, expectedComplete: true, expectedRefresh: false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_PausedClientRequestsRefreshInsteadOfWaiting()
    {
        var tracker = CreateJoinTrackerBehindServer();
        AssertJoinStatus(tracker, JoinLocalTicks, 0L, expectedComplete: false, expectedRefresh: false);
        tracker.BeginCorrection(JoinServerTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, JoinLocalTicks, 0L, expectedComplete: true, expectedRefresh: true);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_StoppedClientAheadCompletesWithoutRefresh()
    {
        // The slowdown stopped the client 200 ticks ahead, inside the limit of 210, and the server stands still too.
        // That is no reason for a new baseline.
        var tracker = CreateJoinTracker(StartTicks);
        RunHeartbeat(tracker, StartTicks, NormalSpeedServerTicks, NormalSpeedFrameTicks);

        tracker.BeginCorrection(NormalSpeedServerTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, NormalSpeedServerTicks + 200L, 0L, expectedComplete: true, expectedRefresh: false);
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

    // The join completes from the lead band and one frame behind the server to the pause lead ahead of it. Farther away
    // the join waits, up to two seconds (400 ticks) on both sides.
    [Theory]
    [InlineData(-401L, true, true)]
    [InlineData(-400L, false, false)]
    [InlineData(-NormalSpeedLeadBandTicks - NormalSpeedFrameTicks - 1L, false, false)]
    [InlineData(-NormalSpeedLeadBandTicks - NormalSpeedFrameTicks, true, false)]
    [InlineData(NormalSpeedPauseLeadTicks - 1L, true, false)]
    [InlineData(NormalSpeedPauseLeadTicks, true, false)]
    [InlineData(NormalSpeedPauseLeadTicks + 1L, false, false)]
    [InlineData(400L, false, false)]
    [InlineData(401L, true, true)]
    public void CompleteCampaignJoinBaseline_CompletesNearServerAndRefreshesFarFromIt(
        long clientLeadTicks,
        bool expectedComplete,
        bool expectedRefresh)
    {
        var tracker = CreateJoinTracker(StartTicks);
        RunHeartbeat(tracker, StartTicks, NormalSpeedServerTicks, NormalSpeedFrameTicks);

        long localTicks = NormalSpeedServerTicks + clientLeadTicks;
        AssertJoinStatus(
            tracker,
            localTicks,
            NormalSpeedFrameTicks,
            expectedComplete: expectedComplete,
            expectedRefresh: expectedRefresh);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_LatencyWidensRefreshLimit()
    {
        // In 0.2 s the server moves on by 40 ticks, so the client is 410 ahead of it and not 450. The limit of 400 grows
        // by the same 40.
        var tracker = CreateJoinTracker(StartTicks);
        RunHeartbeat(tracker, StartTicks, NormalSpeedServerTicks, NormalSpeedFrameTicks);

        tracker.BeginCorrection(NormalSpeedServerTicks, MaxServerProgressTicks, 0.2f);
        AssertJoinStatus(
            tracker,
            NormalSpeedServerTicks + 450L,
            NormalSpeedFrameTicks,
            expectedComplete: false,
            expectedRefresh: false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_LongFrameDoesNotWidenLimitAhead()
    {
        // The server stands still while the client runs 0.2 s and then a one second frame, all at 200 ticks per second.
        // The 240 ticks of lead are past the pause lead of 210. The last frame's 200 ticks are fewer than that, so they
        // don't raise the limit.
        const long localTicks = StartTicks + 240L;
        var tracker = CreateJoinTracker(StartTicks);
        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 40L, 40L, 0.2f));
        Assert.Equal(0L, tracker.PaceFrame(localTicks, 200L, 1f));

        tracker.BeginCorrection(StartTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, 200L, expectedComplete: false, expectedRefresh: false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_LeadOfOneVeryLongFrameCompletes()
    {
        // The server stands still. A 1.2 s frame alone is 240 ticks, more than the pause lead of 210.
        const long localTicks = StartTicks + 240L;
        var tracker = CreateJoinTracker(StartTicks);
        Assert.Equal(0L, tracker.PaceFrame(localTicks, 240L, 1.2f));

        tracker.BeginCorrection(StartTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, 240L, expectedComplete: true, expectedRefresh: false);
    }

    // A frame of 100 ticks is longer than the 70 of the client's speed, so it is the lead band too. The limit behind is
    // the band plus the frame.
    [Theory]
    [InlineData(200L, true)]
    [InlineData(201L, false)]
    public void CompleteCampaignJoinBaseline_LongFrameWidensLimitBehind(long clientLagTicks, bool completes)
    {
        const long frameTicks = 100L;
        const long localTicks = StartTicks + frameTicks;
        var tracker = CreateJoinTracker(StartTicks);
        Assert.Equal(0L, tracker.PaceFrame(localTicks, frameTicks, 0.5f));

        tracker.BeginCorrection(localTicks + clientLagTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, frameTicks, completes, expectedRefresh: false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_LongSpedUpFrameCompletesMoreThanTwoSecondsBehind()
    {
        // The client runs at 200 ticks per second and is 400 behind. That is two seconds, as far as a join may wait.
        var tracker = CreateJoinTracker(StartTicks);
        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 50L, 50L, 0.25f));
        tracker.BeginCorrection(StartTicks + 450L, MaxServerProgressTicks);
        AssertJoinStatus(tracker, StartTicks + 50L, 50L, expectedComplete: false, expectedRefresh: false);

        // The client is 225 behind, 50 past the lead band, which is this frame's 175 ticks, and gets 50 / 1.5 * 0.875,
        // rounded down to 29. The limit behind is twice the 204 it moves, 408, so 406 still completes.
        const long correctedDeltaTicks = 204L;
        const long localTicks = StartTicks + 50L + correctedDeltaTicks;
        Assert.Equal(29L, tracker.PaceFrame(StartTicks + 225L, 175L, 0.875f));
        tracker.BeginCorrection(localTicks + 406L, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, correctedDeltaTicks, expectedComplete: true, expectedRefresh: false);
    }

    // On even frames only the pacing changes the lag, and it stops speeding the client up 80 ticks behind, a frame past
    // the lead band. That has to be close enough to join.
    [Theory]
    [InlineData(75L, 1)]
    // After the first heartbeat the client is 20 ticks short of those 80. With k ticks left a frame adds
    // k / 1.5 * 0.05, so the next tick takes about 30 / k frames. All 20 take about 108 frames, or 22 more heartbeats
    // of 5 frames.
    [InlineData(100L, 23)]
    public void CompleteCampaignJoinBaseline_ClientBehindCompletesOnEvenFrames(long clientLagTicks, int heartbeats)
    {
        var tracker = CreateJoinTracker(StartTicks);
        long localTicks = StartTicks;
        long serverTicks = StartTicks + clientLagTicks;

        for (int heartbeat = 1; heartbeat <= heartbeats; heartbeat++)
        {
            serverTicks += NormalSpeedHeartbeatTicks;
            localTicks = RunHeartbeat(tracker, localTicks, serverTicks, NormalSpeedFrameTicks);
            // The last frame moved its own 10 ticks, or 11 when it was sped up. The limit behind is tighter with 10.
            AssertJoinStatus(
                tracker, localTicks, NormalSpeedFrameTicks, heartbeat == heartbeats, expectedRefresh: false);
        }
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_ClientStoppedByLongFrameCompletesOnceItMovesAgain()
    {
        // The first heartbeat comes late and shows a lead of 220, just past the pause lead of 210.
        var tracker = CreateJoinTracker(StartTicks);
        long localTicks = StartTicks;
        for (int frame = 0; frame < 22; frame++)
        {
            localTicks += NormalSpeedFrameTicks;
            Assert.Equal(0L, tracker.PaceFrame(localTicks, NormalSpeedFrameTicks, FrameSeconds));
        }

        tracker.BeginCorrection(StartTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, NormalSpeedFrameTicks, expectedComplete: false, expectedRefresh: false);

        // The slowdown takes a whole frame of 1.25 s off. Meanwhile the server passes the client and is 75 ahead.
        Assert.Equal(-250L, tracker.PaceFrame(localTicks + 250L, 250L, 1.25f));
        long serverTicks = localTicks + 75L;
        tracker.BeginCorrection(serverTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, 0L, expectedComplete: false, expectedRefresh: false);

        // The client moves with the server again, still 75 behind.
        serverTicks += NormalSpeedHeartbeatTicks;
        localTicks = RunHeartbeat(tracker, localTicks, serverTicks, NormalSpeedFrameTicks);
        Assert.Equal(75L, serverTicks - localTicks);
        AssertJoinStatus(tracker, localTicks, NormalSpeedFrameTicks, expectedComplete: true, expectedRefresh: false);
    }

    [Fact]
    public void CompleteCampaignJoinBaseline_ClientTooFarAheadSlowsDownUntilItCompletes()
    {
        const long firstServerTicks = StartTicks + 100L;
        const long secondServerTicks = firstServerTicks + 100L;
        var tracker = CreateJoinTracker(StartTicks);
        long localTicks = StartTicks;

        // Until the first heartbeat the server is taken to be as fast as the client, so nothing slows the client.
        for (int frame = 0; frame < 25; frame++)
        {
            localTicks += FastForwardFrameTicks;
            Assert.Equal(0L, tracker.PaceFrame(localTicks, FastForwardFrameTicks, FrameSeconds));
        }

        // The heartbeat shows a lead of 900, past the pause lead of 840.
        tracker.BeginCorrection(firstServerTicks, MaxServerProgressTicks);
        AssertJoinStatus(tracker, localTicks, FastForwardFrameTicks, expectedComplete: false, expectedRefresh: false);

        // Without the slowdown the lead would grow to 1000. With it the client stands still for three frames, then moves
        // 2 and 4 ticks, and can join while it is still ahead.
        localTicks = RunHeartbeat(tracker, localTicks, secondServerTicks, FastForwardFrameTicks);
        Assert.Equal(806L, localTicks - secondServerTicks);
        AssertJoinStatus(tracker, localTicks, 4L, expectedComplete: true, expectedRefresh: false);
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
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(0L, 0L, 1f));
        Assert.Equal(0L, tracker.PaceFrame(1000L, 0L, 1f));
    }

    [Fact]
    public void PaceFrame_ClientKeepsLeadBandAfterPause()
    {
        // The client pauses 50 ticks ahead of a server that stands still. The next frame makes that 60, inside the lead
        // band of its speed before the pause.
        var tracker = CreateTrackerWithKnownRates(StartTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 50L, 0L, FrameSeconds));
        Assert.Equal(0L, tracker.PaceFrame(StartTicks + 60L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_ClientStopsAfterLongPauseWithoutHeartbeats()
    {
        // The client pauses 50 ticks ahead of a server that stands still. 27 frames of 0.05 s, the first not counted,
        // make the heartbeat 1.3 s old, past the 1.25 s timeout.
        var tracker = CreateTrackerWithKnownRates(StartTicks, NormalSpeedFrameTicks);

        for (int frame = 0; frame < 27; frame++)
        {
            Assert.Equal(0L, tracker.PaceFrame(StartTicks + 50L, 0L, FrameSeconds));
        }

        Assert.Equal(-NormalSpeedFrameTicks, tracker.PaceFrame(
            StartTicks + 60L, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Fact]
    public void PaceFrame_ServerMovesOnWhileClientIsPaused()
    {
        // In a pause of 1.25 s the server moves on by 250 ticks. That pause is the first frame after the heartbeat, so
        // it doesn't count toward its age.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);
        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks, 0L, 1.25f));

        // The client is 240 behind now, 170 past the lead band, and gets 170 / 1.5 * 0.05, rounded down to 5.
        Assert.Equal(5L, tracker.PaceFrame(
            NormalSpeedServerTicks + NormalSpeedFrameTicks, NormalSpeedFrameTicks, FrameSeconds));
    }

    [Theory]
    [InlineData(100L)]
    [InlineData(-100L)]
    public void PaceFrame_LeadOrLagOfOneLongFrameNeedsNoCorrection(long clientLeadTicks)
    {
        // Past the 70 of the client's speed, but no more than this one frame.
        var tracker = CreateTrackerWithKnownRates(NormalSpeedServerTicks, NormalSpeedFrameTicks);

        Assert.Equal(0L, tracker.PaceFrame(NormalSpeedServerTicks + clientLeadTicks, 100L, 1f));
    }

    // Runs the frames between two heartbeats, then delivers the next one. Fails if a frame moves the client by less than
    // minimumFrameProgress or if the heartbeat asks for a hard sync.
    private static long RunHeartbeat(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long serverTicks,
        long vanillaDeltaTicks,
        long minimumFrameProgress = 0L)
    {
        for (int frame = 0; frame < FramesPerHeartbeat; frame++)
        {
            long frameStartTicks = localTicks;
            localTicks += vanillaDeltaTicks;
            localTicks += tracker.PaceFrame(localTicks, vanillaDeltaTicks, FrameSeconds);
            Assert.InRange(localTicks - frameStartTicks, minimumFrameProgress, long.MaxValue);
        }

        Assert.False(tracker.BeginCorrection(serverTicks, MaxServerProgressTicks));
        return localTicks;
    }

    private static MapTimeTrackerInterface CreateSynchronizedTracker()
    {
        var tracker = new MapTimeTrackerInterface();
        tracker.BeginCorrection(StartTicks, MaxServerProgressTicks);
        tracker.TryConsumeHardSync(out _);
        return tracker;
    }

    // One heartbeat after the start, so both speeds are known.
    private static MapTimeTrackerInterface CreateTrackerWithKnownRates(long serverTicks, long frameTicks)
    {
        var tracker = CreateSynchronizedTracker();
        RunHeartbeat(tracker, StartTicks, serverTicks, frameTicks);
        return tracker;
    }

    private static MapTimeTrackerInterface CreateJoinTracker(long baselineTicks)
    {
        var tracker = CreateSynchronizedTracker();
        tracker.ResetForCampaignJoin();
        tracker.CompleteCampaignJoinBaseline(baselineTicks);
        return tracker;
    }

    // The client has run one frame of 0.1 s and is at 110, 90 ticks behind the server at 200.
    private static MapTimeTrackerInterface CreateJoinTrackerBehindServer()
    {
        var tracker = CreateJoinTracker(StartTicks);
        tracker.PaceFrame(JoinLocalTicks, JoinFrameTicks, 0.1f);
        tracker.BeginCorrection(JoinServerTicks, MaxServerProgressTicks);
        return tracker;
    }

    private static void AssertJoinStatus(
        MapTimeTrackerInterface tracker,
        long localTicks,
        long correctedDeltaTicks,
        bool expectedComplete,
        bool expectedRefresh)
    {
        Assert.Equal(expectedComplete,
            tracker.TryCompleteCampaignJoinCatchUp(localTicks, correctedDeltaTicks, out bool refreshRequired));
        Assert.Equal(expectedRefresh, refreshRequired);
    }
}
