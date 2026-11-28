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

    // A late reply to a cancelled join must leave the cancel intact until the matching removal acknowledgement ends it.
    [Fact]
    public void TryComplete_WhileCancelled_KeepsTheCancelUntilMatchingEndCancelled()
    {
        Assert.True(tracker.TryStart(party, joinedEvent, "map-event-1", "request"));
        Assert.True(tracker.TryCancel(party, joinedEvent, out var cancelledMapEventId));
        Assert.Equal("map-event-1", cancelledMapEventId);

        Assert.False(tracker.TryComplete(party, "request"));
        Assert.True(tracker.IsCancelled(party, joinedEvent));
        Assert.False(tracker.EndCancelled(party, "other-map-event"));
        Assert.True(tracker.IsCancelled(party, joinedEvent));

        Assert.True(tracker.EndCancelled(party, "map-event-1"));
        Assert.False(tracker.IsCancelled(party, joinedEvent));
        Assert.True(tracker.TryStart(party, joinedEvent, "map-event-1", "next request"));
    }
}
