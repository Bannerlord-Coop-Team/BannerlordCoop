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

    // A late reply to a cancelled join must leave the cancel intact until the matching cancel result ends it by request id.
    [Fact]
    public void TryComplete_WhileCancelled_KeepsTheCancelUntilMatchingEndCancelled()
    {
        Assert.True(tracker.TryStart(party, joinedEvent, "map-event-1", "request"));
        Assert.False(tracker.EndCancelled("request"));
        Assert.True(tracker.TryCancel(party, joinedEvent, out var cancelledMapEventId, out var cancelledRequestId));
        Assert.Equal("map-event-1", cancelledMapEventId);
        Assert.Equal("request", cancelledRequestId);

        Assert.False(tracker.TryComplete(party, "request"));
        Assert.True(tracker.IsCancelled(party, joinedEvent));
        Assert.False(tracker.EndCancelled("other-request"));
        Assert.False(tracker.EndCancelled(null));
        Assert.True(tracker.IsCancelled(party, joinedEvent));

        Assert.True(tracker.EndCancelled("request"));
        Assert.False(tracker.IsCancelled(party, joinedEvent));
        Assert.False(tracker.HasRequest(party));
        Assert.False(tracker.HasRequest(null));
        Assert.True(tracker.TryStart(party, joinedEvent, "map-event-1", "next request"));
    }
}
