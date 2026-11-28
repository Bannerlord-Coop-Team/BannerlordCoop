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

    // A late reply to a cancelled join must leave the cancel intact until the server's removal broadcast ends it.
    [Fact]
    public void TryComplete_WhileCancelled_KeepsTheCancelUntilEndCancelled()
    {
        Assert.True(tracker.TryStart(party, joinedEvent, "request"));
        Assert.True(tracker.TryCancel(party, joinedEvent));

        Assert.False(tracker.TryComplete(party, "request"));
        Assert.True(tracker.IsCancelled(party, joinedEvent));

        tracker.EndCancelled(party);
        Assert.False(tracker.IsCancelled(party, joinedEvent));
        Assert.True(tracker.TryStart(party, joinedEvent, "next request"));
    }
}
