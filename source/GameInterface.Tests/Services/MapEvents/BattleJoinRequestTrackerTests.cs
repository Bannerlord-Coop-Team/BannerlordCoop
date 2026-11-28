using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class BattleJoinRequestTrackerTests
{
    private readonly BattleJoinRequestTracker tracker = new BattleJoinRequestTracker();
    private readonly PartyBase party = ObjectHelper.SkipConstructor<PartyBase>();
    private readonly MapEvent joinedEvent = ObjectHelper.SkipConstructor<MapEvent>();

    // A waiting join blocks duplicate starts and ignores wrong reply ids until its matching reply completes it.
    [Fact]
    public void TryStart_WhileWaiting_BlocksDuplicatesUntilMatchingTryComplete()
    {
        Assert.True(tracker.TryStart(party, joinedEvent, "request"));
        Assert.False(tracker.TryStart(party, joinedEvent, "second-request"));
        Assert.True(tracker.HasRequest(party));
        Assert.True(tracker.TryGetWaiting(party, out var waitingEvent, out var waitingRequestId));
        Assert.Same(joinedEvent, waitingEvent);
        Assert.Equal("request", waitingRequestId);

        Assert.False(tracker.TryComplete(party, "other-request"));
        Assert.True(tracker.HasRequest(party));

        Assert.True(tracker.TryComplete(party, "request"));
        Assert.False(tracker.HasRequest(party));
        Assert.False(tracker.HasRequest(null));
        Assert.False(tracker.TryGetWaiting(party, out _, out _));
        Assert.True(tracker.TryStart(party, joinedEvent, "next-request"));
    }
}
